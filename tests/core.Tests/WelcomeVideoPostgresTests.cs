using core.domain.Entities;
using core.domain.Interfaces.EventPublishers;
using core.domain.Services.WelcomeVideo;
using core.infrastructure;
using core.infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using core.infrastructure.Repositories.Platform;

namespace core.Tests;

/// <summary>
/// A PROVA em Postgres real do vídeo de boas-vindas (docs/specs/video-boas-vindas-consultor.md, seção 12.1): a migration cria a tabela e os dois índices únicos parciais, o repositório lê e grava,
/// e o serviço respeita a ordem que os índices exigem (o anterior sai antes do novo entrar). Só roda com <c>CORE_TEST_PG</c>; sem ela é pulado.
/// </summary>
public class WelcomeVideoPostgresTests
{
    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public DateTime Utc { get; set; } = utc;
        public override DateTimeOffset GetUtcNow() => new(Utc, TimeSpan.Zero);
    }

    private sealed class NullPublisher : IWelcomeVideoEventPublisher
    {
        public List<Guid> Removed { get; } = [];
        public Task PublishRemovedAsync(Guid consultantId, Guid videoId, string reason, CancellationToken ct = default) { Removed.Add(videoId); return Task.CompletedTask; }
    }

    private static async Task<(Func<ReColocarmeContext> Make, Func<Task> Drop)> CreateDatabaseAsync()
    {
        var admin = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)!;
        var name = "core_video_" + Guid.NewGuid().ToString("N")[..10];

        await using (var connection = new NpgsqlConnection(admin + ";Database=postgres"))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync();
        }

        var cs = admin + ";Database=" + name;
        ReColocarmeContext Make() => new(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql(cs).Options);
        await using (var migrate = Make())
            await migrate.Database.MigrateAsync();

        async Task Drop()
        {
            NpgsqlConnection.ClearAllPools();
            await using var connection = new NpgsqlConnection(admin + ";Database=postgres");
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }

        return (Make, Drop);
    }

    // Cada operação do serviço usa um contexto novo, como no host (um escopo por chamada).
    private static WelcomeVideoService Service(Func<ReColocarmeContext> make, FixedClock clock, NullPublisher publisher)
        => new(new WelcomeVideoRepository(make()), publisher, clock, new WelcomeVideoConfiguration(), NullLogger<WelcomeVideoService>.Instance);

    private static WelcomeVideoEventProcessor Processor(Func<ReColocarmeContext> make, FixedClock clock) => new(new WelcomeVideoRepository(make()), clock);

    private static ReadOnlyMemory<byte> Body(object value) => System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

    private static async Task<Guid> ReadyAndSubmittedAsync(Func<ReColocarmeContext> make, FixedClock clock, NullPublisher publisher, Guid consultant)
    {
        clock.Utc = clock.Utc.AddMinutes(1);
        var item = await Service(make, clock, publisher).CreateAttemptAsync(consultant, "2026-12-02", true);
        await Service(make, clock, publisher).SaveScriptAsync(consultant, item.Id, "{\"experience\":\"x\"}", "Oi, eu sou Ana.");
        await Processor(make, clock).ProcessAsync(WelcomeVideoEvents.Uploaded, Body(new { videoId = item.Id, consultantId = consultant, originalKey = "k", sizeBytes = 10, contentType = "video/webm", consentConfirmed = true }));
        await Processor(make, clock).ProcessAsync(WelcomeVideoEvents.Processed, Body(new { videoId = item.Id, consultantId = consultant, ok = true, videoKey = "v.mp4", posterKey = "p.jpg", durationSeconds = 41.25, width = 854, height = 480, sizeBytes = 1000 }));
        await Service(make, clock, publisher).SaveTranscriptAsync(consultant, item.Id, "Oi, eu sou Ana.", true);
        await Service(make, clock, publisher).SubmitAsync(consultant, item.Id);
        return item.Id;
    }

    [PostgresFact]
    public async Task O_percurso_inteiro_no_Postgres_real_aprovar_substituir_remover_e_confirmar_a_exclusao()
    {
        var (make, drop) = await CreateDatabaseAsync();
        try
        {
            var clock = new FixedClock(new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc));
            var publisher = new NullPublisher();
            var consultant = Guid.NewGuid();

            var first = await ReadyAndSubmittedAsync(make, clock, publisher, consultant);
            await using (var db = make())
            {
                var row = await db.ConsultantWelcomeVideos.AsNoTracking().SingleAsync(x => x.Id == first);
                Assert.Equal(WelcomeVideoStatus.PendingApproval, row.Status);
                Assert.Equal(41.25m, row.DurationSeconds);
                Assert.Equal("Oi, eu sou Ana.", row.TranscriptText);
            }
            Assert.Contains(consultant, await Service(make, clock, publisher).ConsultantsCountingForMatchAsync([consultant]));

            await Service(make, clock, publisher).ApproveAsync(first, "ana@equipe");

            // Regravar enquanto o aprovado segue no ar, e aprovar o novo: o anterior sai ANTES (índice único do Approved).
            var second = await ReadyAndSubmittedAsync(make, clock, publisher, consultant);
            var view = await Service(make, clock, publisher).GetAsync(consultant);
            Assert.Equal(first, view.Approved!.Id);
            Assert.Equal(second, view.Current!.Id);
            await Service(make, clock, publisher).ApproveAsync(second, "ana@equipe");

            await using (var db = make())
            {
                var rows = await db.ConsultantWelcomeVideos.AsNoTracking().Where(x => x.ConsultantId == consultant).ToListAsync();
                Assert.Equal(WelcomeVideoStatus.Removed, rows.Single(x => x.Id == first).Status);
                Assert.Equal(WelcomeVideoStatus.Approved, rows.Single(x => x.Id == second).Status);
                Assert.Null(rows.Single(x => x.Id == first).VideoKey);
            }
            Assert.Contains(first, publisher.Removed);

            await Service(make, clock, publisher).RemoveAsync(consultant, second);
            Assert.Null((await Service(make, clock, publisher).GetAsync(consultant)).Current);
            Assert.Empty(await Service(make, clock, publisher).ConsultantsCountingForMatchAsync([consultant]));

            // A confirmação do core-media fecha o ciclo; sem ela, a manutenção reenviaria.
            clock.Utc = clock.Utc.AddMinutes(30);
            var pending = await new WelcomeVideoRepository(make()).ListUnconfirmedErasuresAsync(clock.Utc.AddMinutes(-10));
            Assert.Equal(2, pending.Count);
            await Processor(make, clock).ProcessAsync(WelcomeVideoEvents.Erased, Body(new { videoId = first, consultantId = consultant }));
            await Processor(make, clock).ProcessAsync(WelcomeVideoEvents.Erased, Body(new { videoId = second, consultantId = consultant }));
            Assert.Empty(await new WelcomeVideoRepository(make()).ListUnconfirmedErasuresAsync(clock.Utc.AddMinutes(-10)));
        }
        finally
        {
            await drop();
        }
    }

    [PostgresFact]
    public async Task Os_indices_unicos_parciais_barram_dois_aprovados_e_duas_tentativas_em_andamento_do_mesmo_consultor()
    {
        var (make, drop) = await CreateDatabaseAsync();
        try
        {
            var consultant = Guid.NewGuid();
            var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            ConsultantWelcomeVideo Row(WelcomeVideoStatus status) => new()
            {
                Id = Guid.NewGuid(), ConsultantId = consultant, Status = status, ConsentVersion = "v", ConsentAt = now, CreatedAt = now
            };

            await using (var db = make())
            {
                db.ConsultantWelcomeVideos.Add(Row(WelcomeVideoStatus.Approved));
                db.ConsultantWelcomeVideos.Add(Row(WelcomeVideoStatus.TextReview));
                await db.SaveChangesAsync();
            }

            await using (var db = make())
            {
                db.ConsultantWelcomeVideos.Add(Row(WelcomeVideoStatus.Approved));
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }
            await using (var db = make())
            {
                db.ConsultantWelcomeVideos.Add(Row(WelcomeVideoStatus.Recording));
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }

            // Histórico não conta: rejeitados, falhos e removidos podem ser vários, e outro consultor tem os seus.
            await using (var db = make())
            {
                db.ConsultantWelcomeVideos.AddRange(Row(WelcomeVideoStatus.Rejected), Row(WelcomeVideoStatus.Failed), Row(WelcomeVideoStatus.Removed), Row(WelcomeVideoStatus.Removed));
                var other = Row(WelcomeVideoStatus.Approved);
                other.ConsultantId = Guid.NewGuid();
                db.ConsultantWelcomeVideos.Add(other);
                await db.SaveChangesAsync();
            }
        }
        finally
        {
            await drop();
        }
    }
}
