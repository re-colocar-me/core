using core.domain;
using core.domain.Interfaces.Services;
using core.domain.Services.Showcase;
using Grpc.Core;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// A vitrine pública do consultor (docs/specs/divulgacao-linkedin-consultor.md, seção 6.5). As regras ficam em <c>ShowcaseService</c>; aqui só se traduz o id do perfil para o do consultor,
    /// se mapeia o resultado e o erro em código. A página em si é renderizada fora do core, a partir de <see cref="ListPublished"/>.
    /// </summary>
    public class ShowcaseGrpc : Showcase.ShowcaseBase
    {
        private readonly IShowcaseService _showcases;
        private readonly IConversationService _conversations;
        private readonly IShowcasePageService _pages;

        public ShowcaseGrpc(IShowcaseService showcases, IConversationService conversations, IShowcasePageService pages)
        {
            _showcases = showcases;
            _conversations = conversations;
            _pages = pages;
        }

        public override Task<defaultReply> Get(ScConsultantRequest request, ServerCallContext context) => Run(async () =>
        {
            // Quem ainda não é consultor também vê a tela (vazia, desligada): sem consultor não há vitrine nem nome para sugerir.
            var consultantId = await _conversations.ResolveConsultantAsync(ParseId(request.ConsultantId, "consultantId"));
            return Any.Pack(consultantId is null ? ToView(new ShowcaseView(null, string.Empty, false, false, null, null)) : ToView(await _showcases.GetAsync(consultantId.Value)));
        });

        public override Task<defaultReply> Enable(ScEnableRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(ToView(await _showcases.EnableAsync(await ConsultantOf(request.ConsultantId), request.Slug, request.ConsentGiven, request.ConsentVersion))));

        public override Task<defaultReply> Disable(ScConsultantRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(ToView(await _showcases.DisableAsync(await ConsultantOf(request.ConsultantId)))));

        public override Task<defaultReply> ChangeSlug(ScSlugRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(ToView(await _showcases.ChangeSlugAsync(await ConsultantOf(request.ConsultantId), request.Slug))));

        public override Task<defaultReply> ListPublished(Empty request, ServerCallContext context) => Run(async () =>
        {
            var reply = new ScPublishedList();
            reply.Items.AddRange((await _showcases.ListPublishedAsync()).Select(x => new ScPublished { ConsultantId = x.ConsultantId.ToString(), Slug = x.Slug, UpdatedAt = x.UpdatedAt.ToString("O") }));
            return Any.Pack(reply);
        });

        /// <summary>404 quando a página não pode estar no ar (desligada, sem vitrine, conta saindo): é a ordem de retirá-la.</summary>
        public override Task<defaultReply> GetPage(ScPageRequest request, ServerCallContext context) => Run(async () =>
        {
            var page = await _pages.GetAsync(ParseId(request.ConsultantId, "consultantId")) ?? throw new ShowcaseNotFoundException();
            var reply = new ScPage
            {
                Slug = page.Slug, UpdatedAt = page.UpdatedAt.ToString("O"), Name = page.Name, PictureUrl = page.PictureUrl ?? string.Empty, Bio = page.Bio ?? string.Empty,
                PosterKey = page.PosterKey ?? string.Empty, VideoSeconds = page.VideoSeconds ?? 0, RatingCount = page.Rating?.Count ?? 0, RatingAverage = page.Rating?.Average ?? 0
            };
            reply.Specialties.AddRange(page.Specialties);
            reply.Services.AddRange(page.Services.Select(x => new ScPageService { Name = x.Name, Format = x.Format }));
            return Any.Pack(reply);
        });

        private async Task<Guid> ConsultantOf(string ownerProfileId)
            => await _conversations.ResolveConsultantAsync(ParseId(ownerProfileId, "consultantId")) ?? throw new ShowcaseNotFoundException();

        private static Guid ParseId(string value, string name)
            => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"{name} inválido.");

        public static ScView ToView(ShowcaseView v) => new()
        {
            Slug = v.Slug ?? string.Empty, SuggestedSlug = v.SuggestedSlug, Enabled = v.Enabled, CanEditSlug = v.CanEditSlug,
            ConsentAt = v.ConsentAt?.ToString("O") ?? string.Empty, ConsentVersion = v.ConsentVersion ?? string.Empty
        };

        private static async Task<defaultReply> Run(Func<Task<Any>> action)
        {
            var reply = new defaultReply();
            try
            {
                reply.Data = await action();
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex) when (ex is ArgumentException or ShowcaseRuleException)
            {
                reply.Statuscode = 400;
                reply.Error = new error { Code = 400, Message = ex.Message };
            }
            catch (ShowcaseNotFoundException ex)
            {
                reply.Statuscode = 404;
                reply.Error = new error { Code = 404, Message = ex.Message };
            }
            catch (Exception)
            {
                // Falha inesperada: 500 e mensagem genérica; a mensagem da exceção não sai daqui.
                reply.Statuscode = 500;
                reply.Error = new error { Code = 500, Message = "Não foi possível concluir agora. Tente de novo em instantes." };
            }
            return reply;
        }
    }
}
