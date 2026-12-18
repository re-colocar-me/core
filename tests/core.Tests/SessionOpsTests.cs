using core.domain.Interfaces.Infrastructure;
using core.domain.Services.Sessions;
using core.infrastructure;
using core.infrastructure.Repositories;
using core.IoC;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using core.infrastructure.Repositories.Sessions;

namespace core.Tests;

/// <summary>A saúde das entradas nas sessões em vídeo para o backoffice (docs/specs/sessao-em-video-e-chat.md, seção 6.5): o SQL e a porta gRPC.</summary>
public class SessionOpsTests
{
    private sealed class Repo(params JoinAttemptEvent[] events) : ISessionHealthRepository
    {
        public List<ConsultantNoShow> NoShows { get; } = [];
        public Task<List<ConsultantNoShow>> ListConsultantNoShowsSinceAsync(DateTime sinceUtc, int take, CancellationToken ct = default) => Task.FromResult(NoShows.ToList());
        public Task<List<JoinAttemptEvent>> ListJoinAttemptsSinceAsync(DateTime sinceUtc, CancellationToken ct = default) => Task.FromResult(events.ToList());
    }

    private sealed class Boom : ISessionHealthRepository
    {
        public Task<List<ConsultantNoShow>> ListConsultantNoShowsSinceAsync(DateTime sinceUtc, int take, CancellationToken ct = default) => throw new InvalidOperationException("banco fora do ar");
        public Task<List<JoinAttemptEvent>> ListJoinAttemptsSinceAsync(DateTime sinceUtc, CancellationToken ct = default) => throw new InvalidOperationException("banco fora do ar");
    }

    private static core.Services.SessionOpsGrpcService Service(ISessionHealthRepository repo, bool enabled)
        => new(new SessionHealthService(repo, TimeProvider.System), Options.Create(new SessionHostOptions { Enabled = enabled }), NullLogger<core.Services.SessionOpsGrpcService>.Instance);

    private static ServerCallContext Context() => new FakeContext();

    private sealed class FakeContext : ServerCallContext
    {
        protected override string MethodCore => "GetJoinStats";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override Metadata RequestHeadersCore => [];
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new("x", []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    [Fact]
    public void A_consulta_so_le_os_sinais_de_entrada_da_janela_e_so_devolve_ids_e_tipos()
    {
        using var context = new ReColocarmeContext(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);

        var sql = new SessionHealthRepository(context).Query(new DateTime(2026, 12, 17, 15, 0, 0)).ToQueryString();

        Assert.Contains("FROM \"SessionEvents\"", sql);
        Assert.Contains("\"At\" >=", sql);
        Assert.Contains("'Join'", sql);
        Assert.Contains("'JoinFailed'", sql);
        Assert.DoesNotContain("Heartbeat", sql);
    }

    [Fact]
    public async Task Desligada_responde_501_sem_tocar_no_banco()
    {
        var reply = await Service(new Boom(), enabled: false).GetJoinStats(new SopJoinStatsRequest { WindowMinutes = 30 }, Context());

        Assert.Equal(501, reply.Statuscode);
    }

    [Fact]
    public async Task Ligada_devolve_as_contagens()
    {
        var s = Guid.NewGuid();
        var service = Service(new Repo(new JoinAttemptEvent(s, "talent", "JoinFailed"), new JoinAttemptEvent(s, "consultant", "Join")), enabled: true);

        var reply = await service.GetJoinStats(new SopJoinStatsRequest { WindowMinutes = 30 }, Context());

        Assert.Equal(200, reply.Statuscode);
        var stats = reply.Data.Unpack<SopJoinStatsReply>();
        Assert.Equal((2, 1, 30), (stats.Attempts, stats.Failed, stats.WindowMinutes));
    }

    [Fact]
    public async Task Falha_do_banco_vira_500_sem_vazar_a_mensagem()
    {
        var reply = await Service(new Boom(), enabled: true).GetJoinStats(new SopJoinStatsRequest { WindowMinutes = 30 }, Context());

        Assert.Equal(500, reply.Statuscode);
        Assert.DoesNotContain("banco fora do ar", reply.Error.Message);
    }

    [Fact]
    public void A_consulta_das_faltas_traduz_para_sql_e_so_pega_a_falta_de_consultor_ja_fechada_com_o_nome()
    {
        using var context = new ReColocarmeContext(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);

        var sql = new SessionHealthRepository(context).NoShowsQuery(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)).ToQueryString();

        Assert.Contains("FROM \"Sessions\"", sql);
        Assert.Contains("JOIN \"Consultants\"", sql);
        Assert.Contains("\"ClosedAt\" IS NOT NULL", sql);
        Assert.Contains("ORDER BY", sql);
    }

    [Fact]
    public async Task As_faltas_desligada_respondem_501_e_ligada_devolvem_a_lista_e_o_erro_do_banco_vira_500()
    {
        var off = await Service(new Boom(), enabled: false).GetConsultantNoShows(new SopNoShowsRequest { WindowDays = 30 }, Context());
        Assert.Equal(501, off.Statuscode);

        var repo = new Repo();
        var session = Guid.NewGuid();
        var consultant = Guid.NewGuid();
        repo.NoShows.Add(new ConsultantNoShow(session, consultant, "Carla Mendes", new DateTime(2026, 12, 10, 15, 0, 0)));
        var ok = await Service(repo, enabled: true).GetConsultantNoShows(new SopNoShowsRequest { WindowDays = 30 }, Context());
        Assert.Equal(200, ok.Statuscode);
        var reply = ok.Data.Unpack<SopNoShowsReply>();
        var item = Assert.Single(reply.Items);
        Assert.Equal((session.ToString(), consultant.ToString(), "Carla Mendes", 30), (item.SessionId, item.ConsultantId, item.ConsultantName, reply.WindowDays));
        Assert.StartsWith("2026-12-10T15:00:00", item.ClosedAt);

        var boom = await Service(new Boom(), enabled: true).GetConsultantNoShows(new SopNoShowsRequest { WindowDays = 30 }, Context());
        Assert.Equal(500, boom.Statuscode);
        Assert.DoesNotContain("banco fora do ar", boom.Error.Message);
    }
}
