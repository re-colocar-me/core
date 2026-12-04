using System.Reflection;
using core.domain.Services.Showcase;
using core.IoC;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace core.Tests;

/// <summary>O reconciliador diário das páginas da vitrine e a configuração da entrega (docs/specs/divulgacao-linkedin-consultor.md, 6.5).</summary>
public class ShowcaseReconcileJobTests
{
    public class PublisherStub : DispatchProxy
    {
        public int Reconciled { get; set; }
        public Exception? Throw { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IShowcasePublisher.ReconcileAsync)) throw new NotImplementedException(targetMethod?.Name);
            Reconciled++;
            if (Throw is not null) throw Throw;
            return Task.FromResult(new ShowcaseReconcileResult(2, 1, 0));
        }
    }

    private static IConfiguration Config(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    private static (ShowcaseReconcileJob Job, PublisherStub Publisher) Create(IConfiguration configuration)
    {
        var publisher = DispatchProxy.Create<IShowcasePublisher, PublisherStub>();
        var services = new ServiceCollection().AddSingleton(publisher).BuildServiceProvider();
        return (new ShowcaseReconcileJob(services.GetRequiredService<IServiceScopeFactory>(), configuration, NullLogger<ShowcaseReconcileJob>.Instance), (PublisherStub)(object)publisher);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("talvez")]
    public async Task Desligado_por_padrao_so_um_true_explicito_liga(string? value)
    {
        var (job, publisher) = Create(value is null ? Config() : Config((ShowcasePublishing.EnabledKey, value)));

        Assert.Null(await job.TickAsync(default));
        Assert.Equal(0, publisher.Reconciled);
    }

    [Fact]
    public async Task Ligado_reconcilia_e_devolve_o_resultado()
    {
        var (job, publisher) = Create(Config((ShowcasePublishing.EnabledKey, "true")));

        var result = await job.TickAsync(default);

        Assert.Equal(new ShowcaseReconcileResult(2, 1, 0), result);
        Assert.Equal(1, publisher.Reconciled);
    }

    [Fact]
    public async Task Uma_falha_inteira_nao_derruba_o_job_e_a_proxima_rodada_tenta_de_novo()
    {
        var (job, publisher) = Create(Config((ShowcasePublishing.EnabledKey, "true")));
        publisher.Throw = new InvalidOperationException("banco fora");

        Assert.Null(await job.TickAsync(default));

        publisher.Throw = null;
        Assert.NotNull(await job.TickAsync(default));
        Assert.Equal(2, publisher.Reconciled);
    }

    [Fact]
    public void Os_enderecos_da_entrega_vem_da_configuracao_sem_barra_no_fim_e_com_padroes()
    {
        var padrao = ShowcasePublishing.DeliveryFrom(Config());
        Assert.Equal("https://re.colocar-me.com.br/consultor", padrao.PublicBaseUrl);
        Assert.Equal("https://re.colocar-me.com.br/consultor-media", padrao.AssetsBaseUrl);
        Assert.Null(padrao.VideoUrlBase);   // sem a base do vídeo, as páginas saem sem o bloco de vídeo
        // o "Levantar a mão" vai para a tela do consultor no app do talento (o marcador vira o id dele ao publicar), não para a página inicial do site
        Assert.Equal("https://talento-re.colocar-me.com.br/temperar/consultores/{consultantId}", padrao.RaiseHandUrl);

        var configurado = ShowcasePublishing.DeliveryFrom(Config(("Showcase:PublicBaseUrl", "https://x.example/c///"), ("Showcase:VideoUrlBase", "https://media.example/showcase/")));
        Assert.Equal("https://x.example/c", configurado.PublicBaseUrl);
        Assert.Equal("https://media.example/showcase", configurado.VideoUrlBase);
    }
}
