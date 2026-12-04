using System.Reflection;
using Microsoft.Extensions.Configuration;
using core.domain.Interfaces.Services;
using core.domain.Services.Showcase;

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

    /// <summary>Os campos publicáveis: devolve <c>Page</c> (nulo = a página não pode estar no ar).</summary>
    public class PagesStub : DispatchProxy
    {
        public ShowcasePageSource? Page { get; set; }
        public List<Guid> Asked { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Asked.Add((Guid)args![0]!);
            return Task.FromResult(Page);
        }
    }

    /// <summary>O publicador das páginas: anota cada <c>SyncAsync</c> (consultor e endereço de antes) e falha se mandarem.</summary>
    public class PublisherStub : DispatchProxy
    {
        public List<(Guid Consultant, string? Previous)> Synced { get; } = [];
        public bool Fail { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IShowcasePublisher.SyncAsync)) throw new NotImplementedException(targetMethod?.Name);
            if (Fail) throw new InvalidOperationException("broker fora");
            Synced.Add(((Guid)args![0]!, (string?)args[1]));
            return Task.CompletedTask;
        }
    }

    private static (core.Services.ShowcaseGrpc Grpc, ShowcaseStub Showcases, ConversationsStub Conversations) Create() { var (grpc, showcases, conversations, _, _) = CreateAll(); return (grpc, showcases, conversations); }

    private static (core.Services.ShowcaseGrpc Grpc, ShowcaseStub Showcases, ConversationsStub Conversations, PagesStub Pages) CreateWithPages() { var (grpc, showcases, conversations, pages, _) = CreateAll(); return (grpc, showcases, conversations, pages); }

    private static (core.Services.ShowcaseGrpc Grpc, ShowcaseStub Showcases, ConversationsStub Conversations, PagesStub Pages, PublisherStub Publisher) CreateAll(bool publishing = false)
    {
        var showcases = DispatchProxy.Create<IShowcaseService, ShowcaseStub>();
        var conversations = DispatchProxy.Create<IConversationService, ConversationsStub>();
        var pages = DispatchProxy.Create<IShowcasePageService, PagesStub>();
        var publisher = DispatchProxy.Create<IShowcasePublisher, PublisherStub>();
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(publishing ? new Dictionary<string, string?> { [core.IoC.ShowcasePublishing.EnabledKey] = "true" } : []).Build();
        var grpc = new core.Services.ShowcaseGrpc(showcases, conversations, pages, publisher, configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger<core.Services.ShowcaseGrpc>.Instance);
        return (grpc, (ShowcaseStub)(object)showcases, (ConversationsStub)(object)conversations, (PagesStub)(object)pages, (PublisherStub)(object)publisher);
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

    // ---------- Os campos publicáveis da página (a rotina de renderização) ----------

    private static ShowcasePageSource Page(string? poster = "p/abc.jpg", ShowcasePageRating? rating = null) => new(
        "marina-costa", Consent, "Marina Costa", "https://img.example/m.jpg", "Ajudo gente.", ["Transição"], [new ShowcasePageOffering("Mentoria", "Hora/Aula")], poster, poster is null ? null : "v/abc.mp4", poster is null ? null : 42, rating);

    [Fact]
    public async Task A_pagina_sai_com_os_campos_publicaveis_e_a_chave_do_poster()
    {
        var (grpc, _, _, pages) = CreateWithPages();
        pages.Page = Page(rating: new ShowcasePageRating(4.6, 5));

        var reply = await grpc.GetPage(new ScPageRequest { ConsultantId = Consultant.ToString() }, TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        var page = reply.Data.Unpack<ScPage>();
        Assert.Equal("marina-costa", page.Slug);
        Assert.Equal("Marina Costa", page.Name);
        Assert.Equal("Ajudo gente.", page.Bio);
        Assert.Equal(["Transição"], page.Specialties);
        Assert.Equal([("Mentoria", "Hora/Aula")], page.Services.Select(x => (x.Name, x.Format)));
        Assert.Equal("p/abc.jpg", page.PosterKey);
        Assert.Equal(42, page.VideoSeconds);
        Assert.Equal(5, page.RatingCount);
        Assert.Equal(4.6, page.RatingAverage);
        Assert.Equal([Consultant], pages.Asked);   // o id do CONSULTOR, sem passar pela tradução do perfil
    }

    [Fact]
    public async Task Sem_video_e_sem_nota_publica_os_campos_chegam_zerados_e_texto_vazio_no_lugar_de_nulo()
    {
        var (grpc, _, _, pages) = CreateWithPages();
        pages.Page = Page(poster: null) with { PictureUrl = null, Bio = null };

        var page = (await grpc.GetPage(new ScPageRequest { ConsultantId = Consultant.ToString() }, TestServerCallContext.Create())).Data.Unpack<ScPage>();

        Assert.Equal(string.Empty, page.PosterKey);
        Assert.Equal(0, page.VideoSeconds);
        Assert.Equal(0, page.RatingCount);
        Assert.Equal(string.Empty, page.PictureUrl);
        Assert.Equal(string.Empty, page.Bio);
    }

    [Fact]
    public async Task Pagina_que_nao_pode_estar_no_ar_vira_404_que_e_a_ordem_de_retirar()
    {
        var (grpc, _, _, pages) = CreateWithPages();
        pages.Page = null;

        var reply = await grpc.GetPage(new ScPageRequest { ConsultantId = Consultant.ToString() }, TestServerCallContext.Create());

        Assert.Equal(404, reply.Statuscode);
    }

    [Fact]
    public async Task Id_invalido_na_pagina_vira_400_sem_consultar()
    {
        var (grpc, _, _, pages) = CreateWithPages();

        var reply = await grpc.GetPage(new ScPageRequest { ConsultantId = "x" }, TestServerCallContext.Create());

        Assert.Equal(400, reply.Statuscode);
        Assert.Empty(pages.Asked);
    }

    // ---------- A publicação das páginas (ligada só com Showcase:Publisher:Enabled) ----------

    [Fact]
    public async Task Com_a_publicacao_desligada_ligar_nao_le_a_vitrine_antes_nem_avisa_ninguem()
    {
        var (grpc, showcases, _, _, publisher) = CreateAll(publishing: false);

        await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), ConsentGiven = true, ConsentVersion = "v1" }, TestServerCallContext.Create());

        Assert.Equal([$"EnableAsync({Consultant},,True,v1)"], showcases.Calls);
        Assert.Empty(publisher.Synced);
    }

    [Fact]
    public async Task Com_a_publicacao_ligada_ligar_le_o_endereco_de_antes_muda_e_avisa_com_ele()
    {
        var (grpc, showcases, _, _, publisher) = CreateAll(publishing: true);

        var reply = await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), ConsentGiven = true, ConsentVersion = "v1" }, TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        Assert.Equal([$"GetAsync({Consultant})", $"EnableAsync({Consultant},,True,v1)"], showcases.Calls);   // lê o de antes, depois muda
        Assert.Equal([(Consultant, (string?)"marina-costa")], publisher.Synced);
    }

    [Fact]
    public async Task Desligar_e_trocar_o_endereco_tambem_avisam_o_publicador()
    {
        var (grpc, _, _, _, publisher) = CreateAll(publishing: true);

        await grpc.Disable(Mine(), TestServerCallContext.Create());
        await grpc.ChangeSlug(new ScSlugRequest { ConsultantId = Profile.ToString(), Slug = "nova" }, TestServerCallContext.Create());

        Assert.Equal(2, publisher.Synced.Count);
        Assert.All(publisher.Synced, x => Assert.Equal(Consultant, x.Consultant));
    }

    [Fact]
    public async Task Falha_ao_avisar_nao_vira_erro_para_o_consultor_porque_a_mudanca_ja_esta_salva()
    {
        var (grpc, _, _, _, publisher) = CreateAll(publishing: true);
        publisher.Fail = true;

        var reply = await grpc.Disable(Mine(), TestServerCallContext.Create());

        Assert.Equal(200, reply.Statuscode);
        Assert.True(reply.Data.Unpack<ScView>().Enabled);   // a vista devolvida é a do estado salvo
    }

    [Fact]
    public async Task Regra_quebrada_ao_ligar_nao_avisa_ninguem()
    {
        var (grpc, showcases, _, _, publisher) = CreateAll(publishing: true);
        showcases.Throw = new ShowcaseRuleException("Esse endereço já está em uso. Escolha outro.");

        var reply = await grpc.Enable(new ScEnableRequest { ConsultantId = Profile.ToString(), Slug = "x", ConsentGiven = true, ConsentVersion = "v1" }, TestServerCallContext.Create());

        Assert.Equal(400, reply.Statuscode);
        Assert.Empty(publisher.Synced);
    }
}
