using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using core.domain.Services.Sessions;
using core.infrastructure.Repositories;
using Microsoft.Extensions.Options;
using core.infrastructure.Repositories.Sessions;

namespace core.IoC
{
    /// <summary>A chave e o ritmo da sessão em vídeo neste processo (seção <c>Sessions</c>). Os parâmetros das regras (janela, tolerâncias) são lidos da mesma seção por <c>SessionConfiguration</c>.</summary>
    public sealed class SessionHostOptions
    {
        public const string Section = "Sessions";

        /// <summary>Desligada por padrão: sem ela o gRPC responde 501 e o job não roda (nada lê as tabelas, que podem ainda não existir).</summary>
        public bool Enabled { get; set; }

        /// <summary>De quantos em quantos segundos o job fecha as sessões cuja janela acabou. Piso de 10 s.</summary>
        public int CloseEverySeconds { get; set; } = 60;

        /// <summary>O gRPC do <c>core-media</c>, onde ficam as salas de vídeo.</summary>
        public string MediaAddress { get; set; } = "http://core-media:8081";
    }

    public static class SessionRegistration
    {
        public static IServiceCollection AddVideoSessions(this IServiceCollection services, IConfiguration configuration)
        {
            var section = configuration.GetSection(SessionHostOptions.Section);
            services.Configure<SessionHostOptions>(section);
            services.AddSingleton(section.Get<SessionConfiguration>() ?? new SessionConfiguration());
            services.AddTransient<ISessionRepository, SessionRepository>();
            services.AddTransient<ISessionRoomProvider, CoreMediaRoomProvider>();
            services.AddTransient<ISessionService, SessionService>();
            services.AddTransient<core.domain.Interfaces.Infrastructure.ISessionNoteStore, core.infrastructure.ExternalServices.Elasticsearch.SessionNoteStore>();
            services.AddTransient<core.domain.Interfaces.Services.ISessionNoteService, core.domain.Services.Sessions.SessionNoteService>();
            services.AddHostedService<SessionCloseJob>();
            services.AddHostedService<SessionRetentionJob>();
            services.AddSingleton<core.domain.Services.Sessions.SessionNoticeMemory>();
            services.AddTransient<ISessionNoticeRepository, SessionNoticeRepository>();
            services.AddTransient<ISessionNoticeService, core.domain.Services.Sessions.SessionNoticeService>();
            services.AddHostedService<SessionNoticeJob>();
            services.AddTransient<ISessionOutcomeReader, SessionOutcomeReader>();
            services.AddTransient<ISessionHealthRepository, SessionHealthRepository>();
            services.AddTransient<core.domain.Services.Sessions.SessionHealthService>();
            return services;
        }
    }

    /// <summary>
    /// Fecha as sessões cuja janela acabou e grava o resultado (docs/specs/sessao-em-video-e-chat.md, seção 5). Uma falha vira log e a rodada seguinte tenta de novo; nunca derruba o host.
    /// </summary>
    public class SessionCloseJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly SessionHostOptions _options;
        private readonly ILogger<SessionCloseJob> _logger;

        public SessionCloseJob(IServiceScopeFactory scopes, IOptions<SessionHostOptions> options, ILogger<SessionCloseJob> logger)
        {
            _scopes = scopes;
            _options = options.Value;
            _logger = logger;
        }

        public TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(10, _options.CloseEverySeconds));

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled) return;

            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        public async Task TickAsync(CancellationToken ct)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
                var closed = await sessions.CloseDueAsync();
                if (closed > 0)
                    _logger.LogInformation("{Count} sessões em vídeo encerradas.", closed);

                // Reunião esquecida custa por minuto: apaga a sala de toda sessão já fechada.
                var (released, failed) = await sessions.ReleaseRoomsAsync(ct);
                if (released > 0 || failed > 0)
                    _logger.LogInformation("Salas de vídeo apagadas: {Released}; ficaram para a próxima rodada: {Failed}.", released, failed);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Falha ao encerrar sessões em vídeo; nova tentativa em {Seconds} s.", Interval.TotalSeconds);
            }
        }
    }
}

namespace core.IoC
{
    /// <summary>
    /// A retenção da trilha de eventos das sessões em vídeo (docs/specs/sessao-em-video-e-chat.md, seções 16 e 29 (c)), uma vez por dia: apaga os eventos de <b>sessões já fechadas</b> mais velhos que
    /// <c>Sessions:EventRetentionDays</c> (90 por padrão). A linha da sessão fica (resultado e contagens). Só roda com <c>Sessions:Enabled=true</c> (sem ela as tabelas podem nem existir); é
    /// <b>ligada por padrão</b> (é obrigação de privacidade) e <c>SessionRetention:Enabled=false</c> a desliga. Uma falha vira log e a rodada seguinte retoma; nunca derruba o host.
    /// </summary>
    public class SessionRetentionJob : BackgroundService
    {
        public const string EnabledKey = "SessionRetention:Enabled";
        public static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        /// <summary>Depois de subir, espera um pouco: o core acaba de iniciar e a retenção não tem pressa.</summary>
        public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);

        private readonly IServiceScopeFactory _scopes;
        private readonly SessionHostOptions _options;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SessionRetentionJob> _logger;

        public SessionRetentionJob(IServiceScopeFactory scopes, IOptions<SessionHostOptions> options, IConfiguration configuration, ILogger<SessionRetentionJob> logger)
        {
            _scopes = scopes;
            _options = options.Value;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled) return;

            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Uma rodada. Só um <c>false</c> explícito desliga (chave ausente ou valor inválido usam o padrão, que é ligado). Devolve quantos eventos saíram, ou nulo se não rodou.</summary>
        public async Task<int?> TickAsync(CancellationToken ct)
        {
            if (bool.TryParse(_configuration[EnabledKey], out var enabled) && !enabled)
            {
                _logger.LogInformation("A retenção da trilha das sessões em vídeo está desligada ({Key}=false).", EnabledKey);
                return null;
            }

            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var removed = await scope.ServiceProvider.GetRequiredService<ISessionService>().ApplyEventRetentionAsync(ct);
                if (removed > 0)
                    _logger.LogInformation("Retenção das sessões em vídeo: {Count} eventos apagados.", removed);
                return removed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha na retenção da trilha das sessões em vídeo; nova tentativa em {Hours} h.", Interval.TotalHours);
                return null;
            }
        }
    }
}

namespace core.IoC
{
    /// <summary>
    /// Os avisos da sessão em vídeo (docs/specs/sessao-em-video-e-chat.md, seção 10), a cada minuto: lembretes de 24 h e 1 h, sala aberta, "quem você atende já pode estar na sala", falta e o pedido de
    /// avaliação. Só roda com <c>Sessions:Enabled=true</c> <b>e</b> <c>SessionNotices:Enabled=true</c> (desligada por padrão): publicar o código não manda aviso nenhum até alguém ligar de propósito,
    /// depois de os 13 tipos estarem publicados no catálogo do motor (o motor falha fechado para um tipo que não existe). Valor que não é <c>true</c> ou <c>false</c> conta como desligado. Uma falha não
    /// derruba o host; o RabbitMQ fora do ar vira log e a rodada seguinte tenta de novo, sem duplicar (a chave de idempotência é o aviso).
    /// </summary>
    public class SessionNoticeJob : BackgroundService
    {
        public const string EnabledKey = "SessionNotices:Enabled";
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopes;
        private readonly SessionHostOptions _options;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SessionNoticeJob> _logger;
        private bool _loggedDisabled;

        public SessionNoticeJob(IServiceScopeFactory scopes, IOptions<SessionHostOptions> options, IConfiguration configuration, ILogger<SessionNoticeJob> logger)
        {
            _scopes = scopes;
            _options = options.Value;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled) return;

            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Uma rodada. Lê a chave a cada vez.</summary>
        public async Task<SessionNoticeRun?> TickAsync(CancellationToken ct)
        {
            if (!(bool.TryParse(_configuration[EnabledKey], out var enabled) && enabled))
            {
                if (!_loggedDisabled)
                    _logger.LogInformation("Os avisos da sessão em vídeo estão desligados ({Key}=false).", EnabledKey);
                _loggedDisabled = true;
                return null;
            }
            _loggedDisabled = false;

            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var run = await scope.ServiceProvider.GetRequiredService<ISessionNoticeService>().PublishDueAsync(ct);
                if (run.Published > 0)
                    _logger.LogInformation("Avisos da sessão em vídeo: {Published} publicados.", run.Published);
                if (run.Interrupted)
                    _logger.LogWarning("Os avisos da sessão em vídeo pararam no meio: o RabbitMQ não guardou a mensagem. O resto sai na próxima rodada.");
                return run;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha nos avisos da sessão em vídeo; nova tentativa em {Minutes} min.", Interval.TotalMinutes);
                return null;
            }
        }
    }
}
