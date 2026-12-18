using core.domain;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using core.domain.Services.Sessions;
using core.IoC;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Any = Google.Protobuf.WellKnownTypes.Any;
using static core.Services.GrpcSupport;

namespace core.Services
{
    /// <summary>
    /// A sessão em vídeo para os BFFs (docs/specs/sessao-em-video-e-chat.md). <b>Sem autenticação própria</b>, como o resto do core: a porta é interna ao cluster e o BFF manda o perfil do JWT. As regras
    /// ficam em <c>SessionService</c>. Desligada (<c>Sessions:Enabled=false</c>) responde 501 sem tocar no banco.
    /// </summary>
    public class SessionsGrpcService : Sessions.SessionsBase
    {
        private static readonly Dictionary<string, PresenceSignal> Signals = new(StringComparer.Ordinal)
        {
            ["join"] = PresenceSignal.Join, ["heartbeat"] = PresenceSignal.Heartbeat, ["connection-lost"] = PresenceSignal.ConnectionLost,
            ["reconnected"] = PresenceSignal.Reconnected, ["leave"] = PresenceSignal.Leave, ["join-failed"] = PresenceSignal.JoinFailed
        };

        private readonly ISessionService _sessions;
        private readonly SessionHostOptions _options;
        private readonly ILogger<SessionsGrpcService> _logger;

        public SessionsGrpcService(ISessionService sessions, IOptions<SessionHostOptions> options, ILogger<SessionsGrpcService> logger)
        {
            _sessions = sessions;
            _options = options.Value;
            _logger = logger;
        }

        public override Task<defaultReply> GetSession(SesRequest request, ServerCallContext context)
            => Run(() => _sessions.GetAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId")));

        public override Task<defaultReply> SignalSession(SesSignalRequest request, ServerCallContext context)
            => Run(() => _sessions.SignalAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId"),
                Signals.TryGetValue(request.Signal, out var signal) ? signal : throw new ArgumentException("Sinal inválido.")));

        public override Task<defaultReply> EndSession(SesRequest request, ServerCallContext context)
            => Run(() => _sessions.EndAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId")));

        public override Task<defaultReply> OpenRoom(SesRequest request, ServerCallContext context)
            => Reply(async () =>
            {
                var room = await _sessions.OpenRoomAsync(ParseId(request.ScheduleId, "scheduleId"), ParseId(request.ProfileId, "profileId"), context.CancellationToken);
                return new SesRoomReply { MeetingJson = room.MeetingJson, AttendeeJson = room.AttendeeJson, Session = Map(room.Session) };
            });

        private static SesSessionReply Map(SessionView v) => new()
        {
            SessionId = v.SessionId?.ToString() ?? string.Empty, ScheduleId = v.ScheduleId.ToString(), Status = v.Status.ToString(), Role = v.Role == SessionActor.Consultant ? "consultant" : "talent",
            Start = v.Start.ToString("O"), End = v.End.ToString("O"), OpensAt = v.OpensAt.ToString("O"), ClosesAt = v.ClosesAt.ToString("O"), CanJoin = v.CanJoin
        };

        private Task<defaultReply> Run(Func<Task<SessionView>> action) => Reply(async () => Map(await action()));

        private Task<defaultReply> Reply<T>(Func<Task<T>> action) where T : Google.Protobuf.IMessage
            => _options.Enabled
                ? GrpcSupport.Run(action, OnError)
                : Task.FromResult(Failure(501, "A sessão em vídeo ainda não está disponível."));

        private defaultReply OnError(Exception ex)
        {
            switch (ex)
            {
                case ArgumentException:
                    return Failure(400, ex.Message);
                case SessionException session:
                    return Failure(session.Error switch { SessionError.NotFound => 404, SessionError.NotAllowed => 403, SessionError.NotConfirmed => 409, SessionError.Closed => 410, SessionError.OutsideWindow => 425, _ => 400 }, ex.Message);
                case SessionRoomUnavailableException:
                    _logger.LogWarning(ex, "O serviço de vídeo não respondeu ao abrir a sala.");
                    return Failure(503, "O vídeo está indisponível agora. Tente de novo em instantes.");
                default:
                    // O detalhe fica no log; quem chama não recebe mensagem de banco.
                    _logger.LogError(ex, "Falha ao tratar a sessão em vídeo.");
                    return Failure(Constants.FailStatusCode, "Não foi possível tratar a sessão agora.");
            }
        }
    }
}
