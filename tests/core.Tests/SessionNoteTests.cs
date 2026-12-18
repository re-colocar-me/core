using System.Net;
using System.Text;
using System.Text.Json;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using core.domain.Services.Sessions;
using core.infrastructure;
using core.infrastructure.ExternalServices.Elasticsearch;
using core.infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using core.infrastructure.Repositories.Sessions;
using Options = Microsoft.Extensions.Options.Options;

namespace core.Tests;

/// <summary>A nota privada do consultor sobre a sessão (docs/specs/tela-hoje-consultor.md, seção 22): a consulta SQL, o armazenamento no Elasticsearch, o apagador e o gRPC.</summary>
public class SessionNoteTests
{
    private static readonly Guid Schedule = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid Session = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
    private static readonly Guid Profile = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
    private static readonly Guid Talent = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Elasticsearch:Uri"] = "http://es:9200/" }).Build();

    private sealed class RecordingHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.ToString(), body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // ---------- A consulta SQL ----------

    [Fact]
    public void A_consulta_das_sessoes_a_anotar_traduz_para_sql_e_so_pega_realizada_fechada_do_perfil_na_janela()
    {
        using var context = new ReColocarmeContext(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);

        var sql = new SessionRepository(context).CompletedForConsultantQuery(Profile, new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc)).ToQueryString();

        Assert.Contains("FROM \"Sessions\"", sql);
        Assert.Contains("JOIN \"Schedules\"", sql);
        Assert.Contains("\"OwnerId\" =", sql);              // o dono do agendamento é o perfil do consultor
        Assert.Contains("\"ClosedAt\" IS NOT NULL", sql);
        Assert.Contains("\"ClosedAt\" >=", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("DESC", sql);
    }

    // ---------- O armazenamento no Elasticsearch ----------

    [Fact]
    public async Task Salvar_grava_o_documento_da_sessao_com_os_dois_perfis_e_espera_o_indice_atualizar()
    {
        var handler = new RecordingHandler((_, _) => Json("{}"));
        var store = new SessionNoteStore(Config, new HttpClient(handler));

        await store.SaveAsync(new SessionNote(Session, Profile, Talent, "Combinamos revisar o currículo.", new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc)));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal($"http://es:9200/session-notes/_doc/{Session}?refresh=wait_for", request.Url);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(Profile.ToString(), body.RootElement.GetProperty("consultantProfileId").GetString());
        Assert.Equal(Talent.ToString(), body.RootElement.GetProperty("candidateId").GetString());
        Assert.Equal("Combinamos revisar o currículo.", body.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Ler_devolve_a_nota_e_um_404_ou_um_texto_vazio_e_sem_nota()
    {
        var found = new SessionNoteStore(Config, new HttpClient(new RecordingHandler((_, _) =>
            Json($"{{\"_source\":{{\"text\":\"oi\",\"consultantProfileId\":\"{Profile}\",\"candidateId\":\"{Talent}\",\"updatedAt\":\"2026-12-10T12:00:00Z\"}}}}"))));
        var note = await found.GetAsync(Session);
        Assert.Equal(("oi", Profile, Talent), (note!.Text, note.ConsultantProfileId, note.CandidateId));

        Assert.Null(await new SessionNoteStore(Config, new HttpClient(new RecordingHandler((_, _) => Json("{}", HttpStatusCode.NotFound)))).GetAsync(Session));
        Assert.Null(await new SessionNoteStore(Config, new HttpClient(new RecordingHandler((_, _) => Json("{\"_source\":{\"text\":\"  \"}}")))).GetAsync(Session));
    }

    [Fact]
    public async Task Quais_tem_nota_faz_uma_leitura_so_sem_trazer_o_texto_e_indice_inexistente_quer_dizer_nenhuma()
    {
        var other = Guid.NewGuid();
        var handler = new RecordingHandler((_, _) => Json($"{{\"docs\":[{{\"_id\":\"{Session}\",\"found\":true}},{{\"_id\":\"{other}\",\"found\":false}}]}}"));
        var store = new SessionNoteStore(Config, new HttpClient(handler));

        var withNote = await store.WhichHaveNoteAsync([Session, other]);

        Assert.Equal([Session], withNote);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://es:9200/session-notes/_mget?_source=false", request.Url);
        Assert.Contains(Session.ToString(), request.Body);

        var none = new SessionNoteStore(Config, new HttpClient(new RecordingHandler((_, _) => Json("{}", HttpStatusCode.NotFound))));
        Assert.Empty(await none.WhichHaveNoteAsync([Session]));
        Assert.Empty(await store.WhichHaveNoteAsync([]));
        Assert.Single(handler.Requests);   // sem sessões, nem pergunta
    }

    [Fact]
    public async Task Uma_falha_do_Elasticsearch_sobe_em_vez_de_virar_sem_nota()
    {
        var store = new SessionNoteStore(Config, new HttpClient(new RecordingHandler((_, _) => Json("{}", HttpStatusCode.ServiceUnavailable))));
        await Assert.ThrowsAsync<HttpRequestException>(() => store.WhichHaveNoteAsync([Session]));
        await Assert.ThrowsAsync<HttpRequestException>(() => store.SaveAsync(new SessionNote(Session, Profile, Talent, "x", DateTime.UtcNow)));
    }

    // ---------- O apagador de conta ----------

    [Fact]
    public async Task Excluir_a_conta_apaga_as_notas_em_que_a_pessoa_e_o_consultor_ou_o_talento_e_conta_o_que_saiu()
    {
        var handler = new RecordingHandler((request, _) => request.RequestUri!.AbsolutePath.EndsWith("_delete_by_query") ? Json("{\"deleted\":3}") : Json("{}", HttpStatusCode.NotFound));
        var eraser = new PersonalDocumentsEraser(Config, new HttpClient(handler));

        var deleted = await eraser.DeleteAsync(Profile);

        Assert.Equal(3, deleted);   // os três índices antigos não tinham nada (404); as notas saíram
        var query = Assert.Single(handler.Requests, r => r.Url.Contains("session-notes"));
        Assert.Equal(HttpMethod.Post, query.Method);
        Assert.Equal("http://es:9200/session-notes/_delete_by_query?refresh=true&conflicts=proceed", query.Url);
        using var body = JsonDocument.Parse(query.Body);
        var should = body.RootElement.GetProperty("query").GetProperty("bool").GetProperty("should").EnumerateArray().ToList();
        Assert.Contains(should, x => x.GetProperty("term").TryGetProperty("consultantProfileId", out var v) && v.GetString() == Profile.ToString());
        Assert.Contains(should, x => x.GetProperty("term").TryGetProperty("candidateId", out var v) && v.GetString() == Profile.ToString());
    }

    [Fact]
    public async Task Excluir_a_conta_sem_indice_de_notas_nao_e_erro()
    {
        var eraser = new PersonalDocumentsEraser(Config, new HttpClient(new RecordingHandler((_, _) => Json("{}", HttpStatusCode.NotFound))));
        Assert.Equal(0, await eraser.DeleteAsync(Profile));
    }

    // ---------- O gRPC ----------

    private sealed class FakeNotes : ISessionNoteService
    {
        public Exception? Throw { get; set; }
        public List<string> Calls { get; } = [];
        public Task<IReadOnlyList<SessionToNote>> PendingAsync(Guid consultantProfileId, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;
            Calls.Add($"pending:{consultantProfileId}");
            return Task.FromResult<IReadOnlyList<SessionToNote>>([new SessionToNote(Session, Schedule, new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc))]);
        }
        public Task<string?> GetAsync(Guid scheduleId, Guid consultantProfileId, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;
            Calls.Add($"get:{scheduleId}:{consultantProfileId}");
            return Task.FromResult<string?>(null);
        }
        public Task<string> SaveAsync(Guid scheduleId, Guid consultantProfileId, string? text, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;
            Calls.Add($"save:{scheduleId}:{consultantProfileId}:{text}");
            return Task.FromResult(text!.Trim());
        }
    }

    private static (core.Services.SessionNotesGrpcService Grpc, FakeNotes Notes) Create(bool enabled = true)
    {
        var notes = new FakeNotes();
        return (new core.Services.SessionNotesGrpcService(notes, Options.Create(new core.IoC.SessionHostOptions { Enabled = enabled }), NullLogger<core.Services.SessionNotesGrpcService>.Instance), notes);
    }

    [Fact]
    public async Task O_gRPC_traduz_o_pendente_o_ler_e_o_salvar()
    {
        var (grpc, notes) = Create();

        var pending = await grpc.ListPending(new SnProfileRequest { ProfileId = Profile.ToString() }, TestServerCallContext.Create());
        Assert.Equal(200, pending.Statuscode);
        var item = Assert.Single(pending.Data.Unpack<SnPendingReply>().Items);
        Assert.Equal((Session.ToString(), Schedule.ToString()), (item.SessionId, item.ScheduleId));
        Assert.Equal("2026-12-10T09:00:00.0000000Z", item.ClosedAt);

        var read = (await grpc.Get(new SnSessionRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString() }, TestServerCallContext.Create())).Data.Unpack<SnNoteReply>();
        Assert.False(read.Exists);

        var saved = (await grpc.Save(new SnSaveRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString(), Text = " oi " }, TestServerCallContext.Create())).Data.Unpack<SnNoteReply>();
        Assert.Equal(("oi", true), (saved.Text, saved.Exists));
        Assert.Equal([$"pending:{Profile}", $"get:{Schedule}:{Profile}", $"save:{Schedule}:{Profile}: oi "], notes.Calls);
    }

    [Theory]
    [InlineData(typeof(ArgumentException), 400)]
    public async Task O_gRPC_devolve_400_para_texto_invalido_e_id_ruim(Type exception, int code)
    {
        var (grpc, notes) = Create();
        notes.Throw = (Exception)Activator.CreateInstance(exception, "Escreva a nota antes de salvar.")!;
        Assert.Equal(code, (await grpc.Save(new SnSaveRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString(), Text = "" }, TestServerCallContext.Create())).Statuscode);

        Assert.Equal(400, (await grpc.Get(new SnSessionRequest { ScheduleId = "nao-e-guid", ProfileId = Profile.ToString() }, TestServerCallContext.Create())).Statuscode);
    }

    [Fact]
    public async Task O_gRPC_mapeia_nao_encontrada_e_ainda_nao_realizada_e_esconde_falha_interna()
    {
        var (grpc, notes) = Create();
        notes.Throw = new SessionException(SessionError.NotFound, "Sessão não encontrada.");
        Assert.Equal(404, (await grpc.Get(new SnSessionRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString() }, TestServerCallContext.Create())).Statuscode);

        notes.Throw = new SessionException(SessionError.NotAllowed, "Só dá para anotar uma sessão que foi realizada.");
        Assert.Equal(403, (await grpc.Save(new SnSaveRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString(), Text = "x" }, TestServerCallContext.Create())).Statuscode);

        notes.Throw = new HttpRequestException("es:9200 recusou a conexão com a chave secreta");
        var failed = await grpc.ListPending(new SnProfileRequest { ProfileId = Profile.ToString() }, TestServerCallContext.Create());
        Assert.Equal(core.domain.Constants.FailStatusCode, failed.Statuscode);
        Assert.DoesNotContain("es:9200", failed.Error.Message);   // o detalhe não chega a quem chama
    }

    [Fact]
    public async Task Com_a_sessao_em_video_desligada_responde_501_sem_tocar_em_nada()
    {
        var (grpc, notes) = Create(enabled: false);
        Assert.Equal(501, (await grpc.ListPending(new SnProfileRequest { ProfileId = Profile.ToString() }, TestServerCallContext.Create())).Statuscode);
        Assert.Equal(501, (await grpc.Save(new SnSaveRequest { ScheduleId = Schedule.ToString(), ProfileId = Profile.ToString(), Text = "x" }, TestServerCallContext.Create())).Statuscode);
        Assert.Empty(notes.Calls);
    }
}
