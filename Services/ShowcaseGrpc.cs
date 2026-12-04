using core.domain;
using core.domain.Interfaces.Services;
using core.domain.Services.Showcase;
using core.IoC;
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
        private readonly IShowcasePublisher _publisher;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ShowcaseGrpc> _logger;

        public ShowcaseGrpc(IShowcaseService showcases, IConversationService conversations, IShowcasePageService pages, IShowcasePublisher publisher, IConfiguration configuration, ILogger<ShowcaseGrpc> logger)
        {
            _showcases = showcases;
            _conversations = conversations;
            _pages = pages;
            _publisher = publisher;
            _configuration = configuration;
            _logger = logger;
        }

        public override Task<defaultReply> Get(ScConsultantRequest request, ServerCallContext context) => Run(async () =>
        {
            // Quem ainda não é consultor também vê a tela (vazia, desligada): sem consultor não há vitrine nem nome para sugerir.
            var consultantId = await _conversations.ResolveConsultantAsync(ParseId(request.ConsultantId, "consultantId"));
            return Any.Pack(consultantId is null ? ToView(new ShowcaseView(null, string.Empty, false, false, null, null)) : ToView(await _showcases.GetAsync(consultantId.Value)));
        });

        public override Task<defaultReply> Enable(ScEnableRequest request, ServerCallContext context) => Run(async () =>
        {
            var consultantId = await ConsultantOf(request.ConsultantId);
            return Any.Pack(ToView(await Publishing(consultantId, () => _showcases.EnableAsync(consultantId, request.Slug, request.ConsentGiven, request.ConsentVersion))));
        });

        public override Task<defaultReply> Disable(ScConsultantRequest request, ServerCallContext context) => Run(async () =>
        {
            var consultantId = await ConsultantOf(request.ConsultantId);
            return Any.Pack(ToView(await Publishing(consultantId, () => _showcases.DisableAsync(consultantId))));
        });

        public override Task<defaultReply> ChangeSlug(ScSlugRequest request, ServerCallContext context) => Run(async () =>
        {
            var consultantId = await ConsultantOf(request.ConsultantId);
            return Any.Pack(ToView(await Publishing(consultantId, () => _showcases.ChangeSlugAsync(consultantId, request.Slug))));
        });

        /// <summary>
        /// Muda a vitrine e, com a publicação ligada, põe a página no ar ou a tira e retira a do endereço antigo. <b>Em melhor esforço</b>: a mudança já está salva; se o aviso falhar (RabbitMQ fora),
        /// o consultor não vê erro e o reconciliador diário reenvia. Sem a publicação ligada, nada é lido nem enviado.
        /// </summary>
        private async Task<ShowcaseView> Publishing(Guid consultantId, Func<Task<ShowcaseView>> change)
        {
            if (!ShowcasePublishing.IsEnabled(_configuration))
                return await change();

            var previousSlug = (await _showcases.GetAsync(consultantId)).Slug;
            var view = await change();
            try
            {
                await _publisher.SyncAsync(consultantId, previousSlug);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Não foi possível publicar ou retirar a página da vitrine do consultor {ConsultantId} agora; o reconciliador diário reenvia.", consultantId);
            }
            return view;
        }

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
