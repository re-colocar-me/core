using core.domain;
using core.domain.Services.Sessions;
using core.IoC;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// A saúde das sessões em vídeo para o <c>core-backoffice</c> (docs/specs/sessao-em-video-e-chat.md, seção 6.5). <b>Sem autenticação própria</b>, como o resto do core: a porta é interna ao cluster. Só
    /// devolve contagens. Desligada (<c>Sessions:Enabled=false</c>) responde 501 sem tocar no banco (as tabelas podem nem existir).
    /// </summary>
    public class SessionOpsGrpcService : SessionOps.SessionOpsBase
    {
        private readonly SessionHealthService _health;
        private readonly SessionHostOptions _options;
        private readonly ILogger<SessionOpsGrpcService> _logger;

        public SessionOpsGrpcService(SessionHealthService health, IOptions<SessionHostOptions> options, ILogger<SessionOpsGrpcService> logger)
        {
            _health = health;
            _options = options.Value;
            _logger = logger;
        }

        public override async Task<defaultReply> GetJoinStats(SopJoinStatsRequest request, ServerCallContext context)
        {
            if (!_options.Enabled)
                return new defaultReply { Statuscode = 501, Error = new error { Code = 501, Message = "A sessão em vídeo está desligada." } };

            try
            {
                var stats = await _health.JoinStatsAsync(request.WindowMinutes, context.CancellationToken);
                return new defaultReply
                {
                    Statuscode = Constants.SuccessStatusCode,
                    Data = Any.Pack(new SopJoinStatsReply { Attempts = stats.Attempts, Failed = stats.Failed, WindowMinutes = stats.WindowMinutes })
                };
            }
            catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Falha ao medir as entradas das sessões em vídeo.");
                return new defaultReply { Statuscode = 500, Error = new error { Code = 500, Message = "Não foi possível medir as entradas agora." } };
            }
        }
    }
}
