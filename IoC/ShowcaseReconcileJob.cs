using core.domain.Services.Showcase;

namespace core.IoC
{
    /// <summary>Quando a publicação das páginas da vitrine está ligada. <b>Desligada por padrão</b>: só um <c>true</c> explícito liga (<c>Showcase:Publisher:Enabled</c>).</summary>
    public static class ShowcasePublishing
    {
        public const string EnabledKey = "Showcase:Publisher:Enabled";
        public static bool IsEnabled(IConfiguration configuration) => bool.TryParse(configuration[EnabledKey], out var enabled) && enabled;

        /// <summary>Os endereços do ambiente lidos da configuração (<c>Showcase:*</c>); sem barra no fim.</summary>
        public static ShowcaseDelivery DeliveryFrom(IConfiguration configuration) => new(
            (configuration["Showcase:PublicBaseUrl"] ?? "https://re.colocar-me.com.br/consultor").TrimEnd('/'),
            (configuration["Showcase:AssetsBaseUrl"] ?? "https://re.colocar-me.com.br/consultor-media").TrimEnd('/'),
            // A tela do consultor no app do talento; sem sessão, o login lembra o destino e volta para ela (talent-client, afterLogin.js).
            configuration["Showcase:RaiseHandUrl"] ?? "https://talento-re.colocar-me.com.br/temperar/consultores/{consultantId}",
            string.IsNullOrWhiteSpace(configuration["Showcase:VideoUrlBase"]) ? null : configuration["Showcase:VideoUrlBase"]!.TrimEnd('/'),
            configuration["Showcase:DefaultImageUrl"] ?? "https://re.colocar-me.com.br/og-image.png");
    }

    /// <summary>
    /// O reconciliador das páginas da vitrine (docs/specs/divulgacao-linkedin-consultor.md, 6.5), uma vez por dia: reenvia a publicação das vitrines ligadas (a página se atualiza) e a retirada
    /// das desligadas (se um aviso se perdeu, uma página não fica no ar). É a rede de segurança de "desligar tira do ar": o aviso na hora é em melhor esforço, e este job conserta o que falhou.
    /// <b>Desligado por padrão</b> (<c>Showcase:Publisher:Enabled</c>). Uma falha não derruba o core; a rodada seguinte tenta de novo.
    /// </summary>
    public class ShowcaseReconcileJob : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);

        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ShowcaseReconcileJob> _logger;

        public ShowcaseReconcileJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ShowcaseReconcileJob> logger)
        {
            _scopes = scopes;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Uma rodada. Devolve nulo se está desligado, se foi cancelada ou se falhou por inteiro.</summary>
        public async Task<ShowcaseReconcileResult?> TickAsync(CancellationToken ct)
        {
            if (!ShowcasePublishing.IsEnabled(_configuration))
                return null;

            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IShowcasePublisher>().ReconcileAsync(ct);
                _logger.LogInformation("Vitrines reconciliadas: {Published} publicadas, {Retired} retiradas, {Failed} com falha.", result.Published, result.Retired, result.Failed);
                if (result.Failed > 0)
                    _logger.LogWarning("{Failed} vitrine(s) não puderam ser reconciliadas; nova tentativa em {Hours} h.", result.Failed, Interval.TotalHours);
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao reconciliar as vitrines; nova tentativa em {Hours} h.", Interval.TotalHours);
                return null;
            }
        }
    }
}
