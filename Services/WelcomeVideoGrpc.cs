using core.domain;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using Grpc.Core;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// O vídeo de boas-vindas do consultor (docs/specs/video-boas-vindas-consultor.md). As regras ficam em <c>WelcomeVideoService</c>; aqui só se traduz o id do perfil para o do consultor,
    /// se mapeia o resultado e o erro em código. <b>O arquivo nunca passa por aqui</b>: o envio é direto ao armazenamento, pela captura do <c>core-media</c>.
    /// </summary>
    public class WelcomeVideoGrpc : WelcomeVideo.WelcomeVideoBase
    {
        private readonly IWelcomeVideoService _videos;
        private readonly IConversationService _conversations;
        private readonly IConversationRepository _conversationRepository;

        public WelcomeVideoGrpc(IWelcomeVideoService videos, IConversationService conversations, IConversationRepository conversationRepository)
        {
            _videos = videos;
            _conversations = conversations;
            _conversationRepository = conversationRepository;
        }

        public override Task<defaultReply> Get(WvConsultantRequest request, ServerCallContext context) => Run(async () =>
        {
            var consultantId = await _conversations.ResolveConsultantAsync(ParseId(request.ConsultantId, "consultantId"));
            // Quem ainda não é consultor também vê a tela (vazia, com os números padrão): o id sorteado não casa com nenhuma tentativa.
            return Any.Pack(ToView(await _videos.GetAsync(consultantId ?? Guid.NewGuid())));
        });

        public override Task<defaultReply> CreateAttempt(WvCreateAttemptRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.CreateAttemptAsync(await ConsultantOf(request.ConsultantId, createIfMissing: true), request.ConsentVersion, request.ConsentGiven)) }));

        public override Task<defaultReply> SaveScript(WvSaveScriptRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.SaveScriptAsync(await ConsultantOf(request.ConsultantId), ParseId(request.VideoId, "videoId"), request.AnswersJson, request.Text)) }));

        public override Task<defaultReply> SaveTranscript(WvSaveTranscriptRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.SaveTranscriptAsync(await ConsultantOf(request.ConsultantId), ParseId(request.VideoId, "videoId"), request.Text, request.Confirmed)) }));

        public override Task<defaultReply> Submit(WvVideoRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.SubmitAsync(await ConsultantOf(request.ConsultantId), ParseId(request.VideoId, "videoId"))) }));

        public override Task<defaultReply> Remove(WvVideoRequest request, ServerCallContext context) => Run(async () =>
        {
            await _videos.RemoveAsync(await ConsultantOf(request.ConsultantId), ParseId(request.VideoId, "videoId"));
            return Any.Pack(new WvDoneReply());
        });

        public override Task<defaultReply> ListPending(Empty request, ServerCallContext context) => Run(async () =>
        {
            var queue = await _videos.ListPendingApprovalAsync();
            var names = await _conversationRepository.GetConsultantsAsync(queue.Select(x => x.Video.ConsultantId).Distinct());
            var reply = new WvQueueReply();
            reply.Items.AddRange(queue.Select(x => new WvQueueItem
            {
                Video = ToItem(x.Video),
                ConsultantName = names.TryGetValue(x.Video.ConsultantId, out var consultant) ? consultant.Name : string.Empty,
                WaitingSeconds = x.Waiting.TotalSeconds,
                OverTarget = x.OverTarget
            }));
            return Any.Pack(reply);
        });

        public override Task<defaultReply> Approve(WvApproveRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.ApproveAsync(ParseId(request.VideoId, "videoId"), request.Reviewer)) }));

        public override Task<defaultReply> Reject(WvRejectRequest request, ServerCallContext context) => Run(async () =>
            Any.Pack(new WvItemReply { Item = ToItem(await _videos.RejectAsync(ParseId(request.VideoId, "videoId"), request.Reviewer, request.Reason, request.Note)) }));

        public override Task<defaultReply> RemoveByStaff(WvStaffRemoveRequest request, ServerCallContext context) => Run(async () =>
        {
            await _videos.RemoveByStaffAsync(ParseId(request.VideoId, "videoId"), request.Reviewer, request.Reason);
            return Any.Pack(new WvDoneReply());
        });

        // O app do consultor só conhece o id do PERFIL; as tentativas guardam o Consultant.Id, outro Guid. A tradução é aqui.
        private async Task<Guid> ConsultantOf(string ownerProfileId, bool createIfMissing = false)
            => await _conversations.ResolveConsultantAsync(ParseId(ownerProfileId, "consultantId"), createIfMissing) ?? throw new WelcomeVideoNotFoundException();

        private static Guid ParseId(string value, string name)
            => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"{name} inválido.");

        /// <summary>O que cada lado pode ver. Texto vazio no lugar de nulo (o protobuf não tem nulo para texto).</summary>
        public static WvItem ToItem(WelcomeVideoItem v) => new()
        {
            Id = v.Id.ToString(), ConsultantId = v.ConsultantId.ToString(), Status = v.Status.ToString(),
            VideoKey = v.VideoKey ?? string.Empty, PosterKey = v.PosterKey ?? string.Empty, DurationSeconds = (double)(v.DurationSeconds ?? 0),
            ScriptAnswers = v.ScriptAnswers ?? string.Empty, ScriptText = v.ScriptText ?? string.Empty, TranscriptText = v.TranscriptText ?? string.Empty,
            TranscriptConfirmed = v.TranscriptConfirmed, ConsentAt = v.ConsentAt.ToString("O"),
            RejectionReason = v.RejectionReason ?? string.Empty, RejectionNote = v.RejectionNote ?? string.Empty, FailureReason = v.FailureReason ?? string.Empty,
            CreatedAt = v.CreatedAt.ToString("O"), SubmittedAt = v.SubmittedAt?.ToString("O") ?? string.Empty
        };

        public static WvView ToView(WelcomeVideoView view)
        {
            var reply = new WvView { CountsForMatch = view.CountsForMatch, PointsOnSubmit = view.PointsOnSubmit, AttemptsLeftToday = view.AttemptsLeftToday, MatchPoints = view.MatchPoints };
            if (view.Current is not null)
                reply.Current = ToItem(view.Current);
            if (view.Approved is not null)
                reply.Approved = ToItem(view.Approved);
            return reply;
        }

        private static async Task<defaultReply> Run(Func<Task<Any>> action)
        {
            var reply = new defaultReply();
            try
            {
                reply.Data = await action();
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex) when (ex is ArgumentException or WelcomeVideoRuleException)
            {
                reply.Statuscode = 400;
                reply.Error = new error { Code = 400, Message = ex.Message };
            }
            catch (WelcomeVideoNotFoundException ex)
            {
                reply.Statuscode = 404;
                reply.Error = new error { Code = 404, Message = ex.Message };
            }
            catch (Exception)
            {
                // Falha inesperada: 500 e mensagem genérica (Constants.FailStatusCode é 400 e se confundiria com erro de regra; a mensagem da exceção não sai daqui).
                reply.Statuscode = 500;
                reply.Error = new error { Code = 500, Message = "Não foi possível concluir agora. Tente de novo em instantes." };
            }
            return reply;
        }
    }
}
