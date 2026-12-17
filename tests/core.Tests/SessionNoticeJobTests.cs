using core.domain.Interfaces.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace core.Tests;

/// <summary>A chave dos avisos da sessão em vídeo: desligada por padrão (publicar o código não manda aviso nenhum até alguém ligar de propósito).</summary>
public class SessionNoticeJobTests
{
    private sealed class FakeService : ISessionNoticeService
    {
        public int Calls { get; private set; }
        public Exception? Throw { get; set; }
        public SessionNoticeRun Run { get; set; } = new(2, false);
        public Task<SessionNoticeRun> PublishDueAsync(CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return Task.FromResult(Run);
        }
    }

    private static (core.IoC.SessionNoticeJob Job, FakeService Service) Job(string? enabled)
    {
        var service = new FakeService();
        var provider = new ServiceCollection().AddSingleton<ISessionNoticeService>(service).BuildServiceProvider();
        var values = enabled is null ? new Dictionary<string, string?>() : new Dictionary<string, string?> { ["SessionNotices:Enabled"] = enabled };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var job = new core.IoC.SessionNoticeJob(provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new core.IoC.SessionHostOptions { Enabled = true }), configuration, NullLogger<core.IoC.SessionNoticeJob>.Instance);
        return (job, service);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("nao")]
    public async Task Desligado_por_padrao_nao_chama_o_servico_nem_com_valor_invalido(string? enabled)
    {
        var (job, service) = Job(enabled);

        Assert.Null(await job.TickAsync(default));
        Assert.Null(await job.TickAsync(default));

        Assert.Equal(0, service.Calls);
    }

    [Fact]
    public async Task Ligado_roda_o_servico_e_devolve_o_resultado()
    {
        var (job, service) = Job("true");

        var run = await job.TickAsync(default);

        Assert.Equal(1, service.Calls);
        Assert.Equal(new SessionNoticeRun(2, false), run);
    }

    [Fact]
    public async Task Falha_do_servico_vira_log_e_nao_derruba_o_host()
    {
        var (job, service) = Job("true");
        service.Throw = new InvalidOperationException("banco fora do ar");

        Assert.Null(await job.TickAsync(default));
        Assert.Equal(1, service.Calls);
    }
}
