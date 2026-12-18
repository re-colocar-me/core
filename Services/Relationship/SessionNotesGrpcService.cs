using core.domain;
using core.domain.Interfaces.Services;
using core.IoC;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// A nota privada do consultor sobre a sessão (docs/specs/tela-hoje-consultor.md, seção 22). Sem autenticação própria, como o resto do core: a porta é interna ao cluster e o BFF manda o perfil do JWT.
    /// As regras ficam em <c>SessionNoteService</c>. Com a sessão em vídeo desligada (<c>Sessions:Enabled=false</c>) responde 501 sem tocar em nada.
    /// </summary>
    public class SessionNotesGrpcService(ISessionNoteService notes, IOptions<SessionHostOptions> options, ILogger<SessionNotesGrpcService> logger) : SessionNotes.SessionNotesBase
    {
        public override Task<defaultReply> ListPending(SnProfileRequest request, ServerCallContext context)
            => Reply(async () =>
            {
                var reply = new SnPendingReply();
                reply.Items.AddRange((await notes.PendingAsync(ParseId(request.ProfileId, "profileId"), context.CancellationToken))
                    .Select(x => new SnPending { SessionId = x.SessionId.ToString(), ScheduleId = x.ScheduleId.ToString(), ClosedAt = x.ClosedAt.ToString("O") }));
                return reply;
            });

        public override Task<defaultReply> Get(SnSessionRequest request, ServerCallContext context)
            => Reply(async () =>
            {
                var text = await notes.GetAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId"), context.CancellationToken);
                return new SnNoteReply { Text = text ?? string.Empty, Exists = text is not null };
            });

        public override Task<defaultReply> Save(SnSaveRequest request, ServerCallContext context)
            => Reply(async () =>
            {
                var text = await notes.SaveAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId"), request.Text, context.CancellationToken);
                return new SnNoteReply { Text = text, Exists = true };
            });

        private static Guid ParseId(string value, string name)
            => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"{name} inválido.");

        private async Task<defaultReply> Reply<T>(Func<Task<T>> action) where T : Google.Protobuf.IMessage
        {
            if (!options.Value.Enabled)
                return Failure(501, "A sessão em vídeo ainda não está disponível.");

            try
            {
                return new defaultReply { Data = Any.Pack(await action()), Statuscode = Constants.SuccessStatusCode };
            }
            catch (ArgumentException ex)
            {
                return Failure(400, ex.Message);
            }
            catch (SessionException ex)
            {
                return Failure(ex.Error switch { SessionError.NotFound => 404, SessionError.NotAllowed => 403, _ => 400 }, ex.Message);
            }
            catch (Exception ex)
            {
                // O detalhe fica no log (a nota em si nunca); quem chama não recebe mensagem de banco nem de busca.
                logger.LogError(ex, "Falha ao tratar a nota da sessão.");
                return Failure(Constants.FailStatusCode, "Não foi possível tratar a nota agora.");
            }
        }

        private static defaultReply Failure(int code, string message) => new() { Statuscode = code, Error = new error { Code = code, Message = message } };
    }
}
