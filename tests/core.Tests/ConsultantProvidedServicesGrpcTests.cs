using System.Reflection;
using core.domain.Entities;
using core.domain.Interfaces.Services;

namespace core.Tests;

/// <summary>
/// <c>GetProvidedServices</c> (core/Services/Consultant/ConsultantService.cs): o que o consultant-bff recebe de cada serviço oferecido. O passo "Primeiro serviço" do Hoje exige
/// <c>IsActive &amp;&amp; !IsSystem</c>; o RPC não preenchia o <c>IsActive</c> e o passo nunca ficava Feito (2026-12-03, achado na prova ao vivo do vídeo).
/// </summary>
public class ConsultantProvidedServicesGrpcTests
{
    private static ConsultantServiceOffering Offering(string name, bool itemActive, bool itemSystem) => new()
    {
        Id = Guid.NewGuid(),
        ConsultantId = Guid.NewGuid(),
        ServiceItemId = Guid.NewGuid(),
        PriceInLemonCoins = 15,
        ServiceItem = new ConsultantServiceItem { Id = Guid.NewGuid(), Name = name, IsActive = itemActive, IsSystem = itemSystem }
    };

    /// <summary>Só <c>GetProvidedServices</c> existe; qualquer outro método falha alto (o RPC testado não deve tocar em mais nada).</summary>
    public class ServicesStub : DispatchProxy
    {
        public List<ConsultantServiceOffering> Offerings { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IConsultantServices.GetProvidedServices)
                ? Task.FromResult(Offerings)
                : throw new NotImplementedException(targetMethod?.Name);
    }

    private static async Task<List<core.service>> Reply(params ConsultantServiceOffering[] offerings)
    {
        var stub = DispatchProxy.Create<IConsultantServices, ServicesStub>();
        ((ServicesStub)(object)stub).Offerings = [.. offerings];
        var grpc = new core.Services.ConsultantService(null!, stub, null!, null!);

        var reply = await grpc.GetProvidedServices(new OwnerIdRequest { OwnerId = Guid.NewGuid().ToString() }, TestServerCallContext.Create());

        Assert.Equal(core.domain.Constants.SuccessStatusCode, reply.Statuscode);
        return [.. reply.Data.Unpack<GetProvidedServicesReply>().Services];
    }

    [Fact]
    public async Task Servico_do_consultor_com_item_ativo_chega_ativo()
    {
        var services = await Reply(Offering("Revisão de currículo", itemActive: true, itemSystem: false));

        var service = Assert.Single(services);
        Assert.True(service.IsActive);
        Assert.False(service.IsSystem);
    }

    [Fact]
    public async Task Item_desativado_no_catalogo_chega_inativo_e_o_de_sistema_chega_marcado()
    {
        var services = await Reply(
            Offering("Antigo", itemActive: false, itemSystem: false),
            Offering("Primeira conversa grátis", itemActive: true, itemSystem: true));

        var old = services.Single(s => s.Name == "Antigo");
        Assert.False(old.IsActive);
        var free = services.Single(s => s.Name == "Primeira conversa grátis");
        Assert.True(free.IsActive);
        Assert.True(free.IsSystem);
    }
}
