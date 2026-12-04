using System.Reflection;
using core.domain.Interfaces.Services;

namespace core.Tests;

/// <summary>A vitrine pública do consultor na porta gRPC do <c>core</c> (docs/specs/divulgacao-linkedin-consultor.md, seção 6.5): a tradução do perfil para o consultor, dos erros em código e da vista em mensagem.</summary>
public class ShowcaseGrpcTests
{
    private static readonly Guid Profile = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Consultant = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly DateTime Consent = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Um serviço de vitrine de mentira: devolve o que o teste pôs em <c>View</c> (ou lança <c>Throw</c>) e anota cada chamada.</summary>
    public class ShowcaseStub : DispatchProxy
    {
        public ShowcaseView View { get; set; } = new("marina-costa", "marina-costa", true, true, Consent, "v1");
        public Exception? Throw { get; set; }
        public List<PublishedShowcase> Published { get; set; } = [];
        public List<string> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add($"{targetMethod!.Name}({string.Join(",", args!.Select(a => a?.ToString() ?? "null"))})");
            if (Throw is not null) throw Throw;
            return targetMethod.Name == nameof(IShowcaseService.ListPublishedAsync) ? Task.FromResult(Published) : Task.FromResult(View);
        }
    }

    /// <summary>A resolução perfil → consultor: devolve <c>Resolved</c> (nulo = quem não é consultor). Qualquer outro método falha alto.</summary>
    public class ConversationsStub : DispatchProxy
    {
        public Guid? Resolved { get; set; } = Consultant;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IConversationService.ResolveConsultantAsync)) throw new NotImplementedException(targetMethod?.Name);
            return Task.FromResult(Resolved);
        }
    }

    private static (core.Services.ShowcaseGrpc Grpc, ShowcaseStub Showcases, ConversationsStub Conversations) Create()
    {
        var showcases = DispatchProxy.Create<IShowcaseService, ShowcaseStub>();
        var conversations = DispatchProxy.Create<IConversationService, ConversationsStub>();
        return (new core.Services.ShowcaseGrpc(showcases, conversations), (ShowcaseStub)(object)showcases, (ConversationsStub)(object)conversations);
    }

    private static ScConsultantRequest Mine() => new() { ConsultantId = Profile.ToString() };

    [Fact]
    public async Task Ver_a_vitrine_de_consultor_devolve_o_endereco_o_sugerido_se_esta_ligada_se_pode_trocar_e_o_consentimento()
    {
        var (grpc, showcases, _) = Create();

        var reply = await grpc.Get(Mine(), TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        var view = reply.Data.Unpack<ScView>();
        Assert.Equal("marina-costa", view.Slug);
        Assert.Equal("marina-costa", view.SuggestedSlug);
        Assert.True(view.Enabled);
        Assert.True(view.CanEditSlug);
        Assert.Equal(Consent.ToString("O"), view.ConsentAt);
        Assert.Equal("v1", view.ConsentVersion);
        Assert.Equal([$"GetAsync({Consultant})"], showcases.Calls);       // pelo id do CONSULTOR, não pelo do perfil
    }

    [Fact]
    public async Task Ver_a_vitrine_de_quem_ainda_nao_e_consultor_devolve_a_vista_vazia_e_desligada_sem_chamar_o_servico()
    {
        var (grpc, showcases, conversations) = Create();
        conversations.Resolved = null;

        var reply = await grpc.Get(Mine(), TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        var view = reply.Data.Unpack<ScView>();
        Assert.Equal(string.Empty, view.Slug);
        Assert.Equal(string.Empty, view.SuggestedSlug);
        Assert.False(view.Enabled);
        Assert.False(view.CanEditSlug);
        Assert.Equal(string.Empty, view.ConsentAt);
        Assert.Empty(showcases.Calls);
    }

    [Fact]
    public async Task Uma_vitrine_nunca_criada_chega_com_texto_vazio_no_lugar_de_nulo()
    {
        var (grpc, showcases, _) = Create();
        showcases.View = new ShowcaseView(null, "marina-costa", false, false, null, null);

        var view = (await grpc.Get(Mine(), TestServerCallContext.Create())).Data.Unpack<ScView>();

        Assert.Equal(string.Empty, view.Slug);
        Assert.Equal("marina-costa", view.SuggestedSlug);
        Assert.Equal(string.Empty, view.ConsentAt);
        Assert.Equal(string.Empty, view.ConsentVersion);
    }

    [Fact]
    public async Task Ligar_leva_o_endereco_o_consentimento_e_a_versao_ao_servico_com_o_id_do_consultor()
    {
        var (grpc, showcases, _) = Create();

        var reply = await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), Slug = "marina-carreira", ConsentGiven = true, ConsentVersion = "v1" }, TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        Assert.Equal([$"EnableAsync({Consultant},marina-carreira,True,v1)"], showcases.Calls);
    }

    [Fact]
    public async Task Desligar_e_trocar_o_endereco_chamam_o_servico_com_o_id_do_consultor()
    {
        var (grpc, showcases, _) = Create();

        Assert.Equal(200, (await grpc.Disable(Mine(), TestServerCallContext.Create())).Statuscode);
        Assert.Equal(200, (await grpc.ChangeSlug(new ScSlugRequest { ConsultantId = Profile.ToString(), Slug = "nova" }, TestServerCallContext.Create())).Statuscode);

        Assert.Equal([$"DisableAsync({Consultant})", $"ChangeSlugAsync({Consultant},nova)"], showcases.Calls);
    }

    [Theory]
    [InlineData("enable")]
    [InlineData("disable")]
    [InlineData("slug")]
    public async Task Quem_nao_e_consultor_nao_liga_nem_desliga_nem_troca_e_recebe_404_sem_chamar_o_servico(string action)
    {
        var (grpc, showcases, conversations) = Create();
        conversations.Resolved = null;
        var context = TestServerCallContext.Create();

        var reply = action switch
        {
            "enable" => await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), ConsentGiven = true, ConsentVersion = "v1" }, context),
            "disable" => await grpc.Disable(Mine(), context),
            _ => await grpc.ChangeSlug(new ScSlugRequest { ConsultantId = Profile.ToString(), Slug = "x" }, context)
        };

        Assert.Equal(404, reply.Statuscode);
        Assert.Equal("Consultor não encontrado.", reply.Error.Message);
        Assert.Empty(showcases.Calls);
    }

    [Fact]
    public async Task Regra_quebrada_vira_400_com_a_mensagem_para_o_consultor()
    {
        var (grpc, showcases, _) = Create();
        showcases.Throw = new ShowcaseRuleException("Esse endereço já está em uso. Escolha outro.");

        var reply = await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), Slug = "x", ConsentGiven = true, ConsentVersion = "v1" }, TestServerCallContext.Create());

        Assert.Equal(400, reply.Statuscode);
        Assert.Equal("Esse endereço já está em uso. Escolha outro.", reply.Error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("não-é-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Id_invalido_vira_400_e_nada_e_chamado(string id)
    {
        var (grpc, showcases, _) = Create();

        var reply = await grpc.Disable(new ScConsultantRequest { ConsultantId = id }, TestServerCallContext.Create());

        Assert.Equal(400, reply.Statuscode);
        Assert.Equal("consultantId inválido.", reply.Error.Message);
        Assert.Empty(showcases.Calls);
    }

    [Fact]
    public async Task Falha_inesperada_vira_500_com_mensagem_generica_sem_vazar_a_da_excecao()
    {
        var (grpc, showcases, _) = Create();
        showcases.Throw = new InvalidOperationException("senha do banco: hunter2");

        var reply = await grpc.Get(Mine(), TestServerCallContext.Create());

        Assert.Equal(500, reply.Statuscode);
        Assert.DoesNotContain("hunter2", reply.Error.Message);
        Assert.Contains("Tente de novo", reply.Error.Message);
    }

    [Fact]
    public async Task As_publicadas_saem_com_o_consultor_o_endereco_e_a_data_e_nada_mais()
    {
        var (grpc, showcases, _) = Create();
        showcases.Published = [new PublishedShowcase(Consultant, "marina-costa", Consent), new PublishedShowcase(Guid.Parse("cccccccc-0000-0000-0000-000000000002"), "paulo-dias", Consent.AddDays(1))];

        var reply = await grpc.ListPublished(new Empty(), TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        var items = reply.Data.Unpack<ScPublishedList>().Items;
        Assert.Equal(["marina-costa", "paulo-dias"], items.Select(x => x.Slug));
        Assert.Equal(Consultant.ToString(), items[0].ConsultantId);
        Assert.Equal(Consent.ToString("O"), items[0].UpdatedAt);
    }
}
