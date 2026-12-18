using core.domain.Entities;
using core.domain.Interfaces.Infrastructure;
using core.domain.Enums;
using core.domain.Services.Sessions;
using core.infrastructure;
using core.infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using core.infrastructure.Repositories.Erasure;
using core.infrastructure.Repositories.Sessions;

namespace core.Tests;

/// <summary>A sessão em vídeo num Postgres de verdade (docs/specs/sessao-em-video-e-chat.md): a migração, o índice único, a versão da linha e o ciclo pelo serviço. Só com <c>CORE_TEST_PG</c>.</summary>
public class SessionPostgresTests
{
    private static readonly DateTime StartUtc = new(2026, 12, 1, 17, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WallStart = new(2026, 12, 1, 14, 0, 0, DateTimeKind.Utc);      // 14h de Brasília

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; } = StartUtc;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private static async Task<(Func<ReColocarmeContext> Fresh, Func<Task> Drop)> CreateDatabaseAsync()
    {
        var admin = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)!;
        var name = "core_session_" + Guid.NewGuid().ToString("N")[..10];
        await using (var connection = new NpgsqlConnection(admin + ";Database=postgres"))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync();
        }

        ReColocarmeContext Make() => new(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql(admin + ";Database=" + name).Options);
        await using (var context = Make())
            await context.Database.MigrateAsync();

        return (Make, async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await using var connection = new NpgsqlConnection(admin + ";Database=postgres");
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        });
    }

    private static async Task<(Guid ScheduleId, Guid ConsultantProfile, Guid Talent)> SeedAsync(ReColocarmeContext db)
    {
        var consultantProfile = Guid.NewGuid();
        var talent = Guid.NewGuid();
        var purchase = new ServicePurchase
        {
            Id = Guid.NewGuid(), CandidateId = talent, Candidate = new CandidateSnapshot { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, ConsultantId = Guid.NewGuid(), OfferingId = Guid.NewGuid(),
            ServiceName = "Mentoria", TotalSessions = 1, UnitPriceInLemonCoins = 10, TotalPriceInLemonCoins = 10, WalletDebitTransactionId = Guid.NewGuid()
        };
        var schedule = new Schedule
        {
            Id = Guid.NewGuid(), OwnerId = consultantProfile, Recipient = new ScheduleRecipient { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, StartTime = WallStart, EndTime = WallStart.AddMinutes(60),
            Status = ScheduleStatus.Confirmed, ServicePurchaseId = purchase.Id
        };
        db.ServicePurchases.Add(purchase);
        db.Schedules.Add(schedule);
        await db.SaveChangesAsync();
        return (schedule.Id, consultantProfile, talent);
    }

    [PostgresFact]
    public async Task A_sessao_grava_e_le_recusa_a_segunda_do_mesmo_horario_e_a_gravacao_sobre_estado_velho()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            Guid scheduleId, consultantProfile, talent;
            await using (var db = fresh()) (scheduleId, consultantProfile, talent) = await SeedAsync(db);

            await using (var db = fresh())
            {
                var row = await new SessionRepository(db).FindScheduleAsync(scheduleId);
                Assert.Equal((consultantProfile, talent, WallStart, ScheduleStatus.Confirmed, ServicePurchaseStatus.Active), (row!.ConsultantProfileId, row.CandidateId, row.StartWallClock, row.ScheduleStatus, row.PurchaseStatus));
                Assert.Null(await new SessionRepository(db).FindScheduleAsync(Guid.NewGuid()));
            }

            Session NewSession() => new() { Id = Guid.NewGuid(), ScheduleId = scheduleId, ServicePurchaseId = Guid.NewGuid(), ConsultantId = Guid.NewGuid(), CandidateId = talent, ScheduledStart = StartUtc, ScheduledEnd = StartUtc.AddMinutes(60) };
            SessionEvent Event(Session s) => new() { Id = Guid.NewGuid(), SessionId = s.Id, Actor = "talent", Type = "Join", At = StartUtc };

            var first = NewSession();
            await using (var db = fresh()) Assert.True(await new SessionRepository(db).TryAddAsync(first, Event(first)));
            var second = NewSession();
            await using (var db = fresh()) Assert.False(await new SessionRepository(db).TryAddAsync(second, Event(second)));

            // Dois lados leem o mesmo estado; o primeiro grava, o segundo é recusado e não deixa o fato dele para trás.
            await using var dbA = fresh();
            await using var dbB = fresh();
            var a = new SessionRepository(dbA);
            var b = new SessionRepository(dbB);
            var readA = (await a.GetByScheduleAsync(scheduleId))!;
            var readB = (await b.GetByScheduleAsync(scheduleId))!;
            Assert.NotEqual(0u, readA.Version);

            readA.Consultant.Connections = 1;
            readA.Consultant.LastSeenAt = StartUtc;
            Assert.True(await a.TrySaveAsync(readA, Event(readA)));
            readB.Talent.Connections = 1;
            Assert.False(await b.TrySaveAsync(readB, Event(readB)));

            var after = (await b.GetByScheduleAsync(scheduleId))!;
            Assert.Equal((1, 0, StartUtc), (after.Consultant.Connections, after.Talent.Connections, after.Consultant.LastSeenAt!.Value));
            await using (var db = fresh()) Assert.Equal(2, await db.SessionEvents.CountAsync());

            // Gravar de novo, em seguida, no mesmo repositório: a versão nova vale.
            after.Talent.Connections = 1;
            Assert.True(await b.TrySaveAsync(after, null));
            after.OverlapSeconds = 5;
            Assert.True(await b.TrySaveAsync(after, null));
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task A_exclusao_do_talento_mantem_a_sessao_e_o_resultado_e_apaga_a_trilha_e_o_id_da_reuniao_so_das_dele()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var talent = Guid.NewGuid();
            Session Session(Guid candidateId) => new()
            {
                Id = Guid.NewGuid(), ScheduleId = Guid.NewGuid(), ServicePurchaseId = Guid.NewGuid(), ConsultantId = Guid.NewGuid(), CandidateId = candidateId, Status = SessionStatus.Completed,
                ScheduledStart = StartUtc, ScheduledEnd = StartUtc.AddHours(1), ClosedAt = StartUtc.AddHours(2), ChimeMeetingId = "reuniao-1", OverlapSeconds = 2000
            };
            var mine = Session(talent);
            var theirs = Session(Guid.NewGuid());
            await using (var db = fresh())
            {
                db.Sessions.AddRange(mine, theirs);
                db.SessionEvents.AddRange(
                    new SessionEvent { Id = Guid.NewGuid(), SessionId = mine.Id, Actor = "talent", Type = "Join", At = StartUtc },
                    new SessionEvent { Id = Guid.NewGuid(), SessionId = mine.Id, Actor = "consultant", Type = "Join", At = StartUtc },
                    new SessionEvent { Id = Guid.NewGuid(), SessionId = theirs.Id, Actor = "talent", Type = "Join", At = StartUtc });
                await db.SaveChangesAsync();
            }

            await using (var db = fresh()) await new AccountErasureRepository(db).EraseTalentAsync(talent);
            await using (var db = fresh()) await new AccountErasureRepository(db).EraseTalentAsync(talent);

            await using var check = fresh();
            var kept = await check.Sessions.AsNoTracking().SingleAsync(x => x.Id == mine.Id);
            Assert.Equal((SessionStatus.Completed, 2000, (string?)null), (kept.Status, kept.OverlapSeconds, kept.ChimeMeetingId));
            Assert.Equal(theirs.Id, Assert.Single(await check.SessionEvents.AsNoTracking().ToListAsync()).SessionId);
            Assert.Equal("reuniao-1", (await check.Sessions.AsNoTracking().SingleAsync(x => x.Id == theirs.Id)).ChimeMeetingId);
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task A_exclusao_do_talento_cancela_so_o_horario_que_ainda_nao_comecou_avisa_o_consultor_uma_vez_e_nao_toca_nos_de_outra_pessoa()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var talent = Guid.NewGuid();
            var consultantProfile = Guid.NewGuid();
            var wallNow = core.domain.Services.Reviews.ReviewRules.SchedulesNow(DateTime.UtcNow);
            ServicePurchase Purchase(Guid candidate) => new()
            {
                Id = Guid.NewGuid(), CandidateId = candidate, Candidate = new CandidateSnapshot { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, ConsultantId = Guid.NewGuid(), OfferingId = Guid.NewGuid(),
                ServiceName = "Mentoria", TotalSessions = 1, UnitPriceInLemonCoins = 10, TotalPriceInLemonCoins = 10, WalletDebitTransactionId = Guid.NewGuid()
            };
            Schedule Schedule(Guid purchaseId, DateTime start, ScheduleStatus status = ScheduleStatus.Confirmed) => new()
            {
                Id = Guid.NewGuid(), OwnerId = consultantProfile, Recipient = new ScheduleRecipient { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, StartTime = start, EndTime = start.AddMinutes(60),
                Status = status, ServicePurchaseId = purchaseId
            };
            var mine = Purchase(talent);
            var others = Purchase(Guid.NewGuid());
            var future = Schedule(mine.Id, wallNow.AddDays(2));
            var started = Schedule(mine.Id, wallNow.AddMinutes(-10));
            var alreadyCanceled = Schedule(mine.Id, wallNow.AddDays(3), ScheduleStatus.Canceled);
            var theirs = Schedule(others.Id, wallNow.AddDays(2));
            await using (var db = fresh())
            {
                db.ServicePurchases.AddRange(mine, others);
                db.Schedules.AddRange(future, started, alreadyCanceled, theirs);
                await db.SaveChangesAsync();
            }

            AccountErasureReport report;
            await using (var db = fresh()) report = await new AccountErasureRepository(db).EraseTalentAsync(talent);
            await using (var db = fresh()) await new AccountErasureRepository(db).EraseTalentAsync(talent);

            Assert.Equal(1, report.SchedulesCanceled);
            await using var check = fresh();
            async Task<ScheduleStatus> StatusOf(Guid id) => (await check.Schedules.AsNoTracking().SingleAsync(x => x.Id == id)).Status;
            Assert.Equal(ScheduleStatus.Canceled, await StatusOf(future.Id));
            Assert.Equal(ScheduleStatus.Confirmed, await StatusOf(started.Id));
            Assert.Equal(ScheduleStatus.Canceled, await StatusOf(alreadyCanceled.Id));
            Assert.Equal(ScheduleStatus.Confirmed, await StatusOf(theirs.Id));
            var notice = Assert.Single(await check.Notifications.AsNoTracking().Where(x => x.Owner == consultantProfile).ToListAsync());
            Assert.Equal("Sessão cancelada", notice.Title);
            Assert.Contains("Mentoria", notice.Body);
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task A_retencao_apaga_so_a_trilha_velha_de_sessao_fechada_e_mantem_a_linha_a_trilha_nova_e_a_de_sessao_aberta()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-90);
            Session Session(bool closed) => new()
            {
                Id = Guid.NewGuid(), ScheduleId = Guid.NewGuid(), ServicePurchaseId = Guid.NewGuid(), ConsultantId = Guid.NewGuid(), CandidateId = Guid.NewGuid(),
                Status = closed ? SessionStatus.Completed : SessionStatus.Open, ScheduledStart = StartUtc, ScheduledEnd = StartUtc.AddHours(1), ClosedAt = closed ? StartUtc.AddHours(2) : null
            };
            SessionEvent Event(Session s, DateTime at) => new() { Id = Guid.NewGuid(), SessionId = s.Id, Actor = "talent", Type = "Join", At = at };
            var closedSession = Session(true);
            var openSession = Session(false);
            var oldOfClosed = Event(closedSession, cutoff.AddDays(-1));
            var newOfClosed = Event(closedSession, cutoff.AddDays(1));
            var oldOfOpen = Event(openSession, cutoff.AddDays(-1));
            await using (var db = fresh())
            {
                db.Sessions.AddRange(closedSession, openSession);
                db.SessionEvents.AddRange(oldOfClosed, newOfClosed, oldOfOpen);
                await db.SaveChangesAsync();
            }

            int removed, again;
            await using (var db = fresh()) removed = await new SessionRepository(db).DeleteEventsBeforeAsync(cutoff);
            await using (var db = fresh()) again = await new SessionRepository(db).DeleteEventsBeforeAsync(cutoff);

            Assert.Equal((1, 0), (removed, again));
            await using var check = fresh();
            var left = await check.SessionEvents.AsNoTracking().Select(x => x.Id).ToListAsync();
            Assert.Equal([newOfClosed.Id, oldOfOpen.Id], left.OrderBy(x => x == newOfClosed.Id ? 0 : 1).ToList());
            Assert.Equal(2, await check.Sessions.AsNoTracking().CountAsync());
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task O_fechamento_cria_a_falta_so_do_horario_sem_sessao_dentro_do_corte_e_a_avaliacao_passa_a_exigir_a_sessao_completada()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var wallNow = core.domain.Services.Reviews.ReviewRules.SchedulesNow(DateTime.UtcNow);
            var candidate = Guid.NewGuid();
            var profile = Guid.NewGuid();
            ServicePurchase Purchase(ServicePurchaseStatus status = ServicePurchaseStatus.Active) => new()
            {
                Id = Guid.NewGuid(), CandidateId = candidate, Candidate = new CandidateSnapshot { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, ConsultantId = Guid.NewGuid(), OfferingId = Guid.NewGuid(),
                ServiceName = "Mentoria", TotalSessions = 1, UnitPriceInLemonCoins = 10, TotalPriceInLemonCoins = 10, WalletDebitTransactionId = Guid.NewGuid(), Status = status
            };
            Schedule Schedule(Guid purchaseId, DateTime start, ScheduleStatus status = ScheduleStatus.Confirmed) => new()
            {
                Id = Guid.NewGuid(), OwnerId = profile, Recipient = new ScheduleRecipient { Name = new PersonName { FirstName = "Ana", LastName = "Lima" } }, StartTime = start, EndTime = start.AddMinutes(60),
                Status = status, ServicePurchaseId = purchaseId
            };
            var active = Purchase();
            var inactive = Purchase(ServicePurchaseStatus.Canceled);
            var missed = Schedule(active.Id, wallNow.AddHours(-5));                          // passou, ninguém abriu a sala
            var beforeCutoff = Schedule(active.Id, wallNow.AddDays(-5));                     // anterior ao corte: regra derivada
            var recent = Schedule(active.Id, wallNow.AddMinutes(-20));                       // a janela ainda não fechou
            var canceled = Schedule(active.Id, wallNow.AddHours(-6), ScheduleStatus.Canceled);
            var ofInactive = Schedule(inactive.Id, wallNow.AddHours(-7));
            var withSession = Schedule(active.Id, wallNow.AddHours(-8));                      // alguém abriu: o fechamento normal cuida
            await using (var db = fresh())
            {
                db.ServicePurchases.AddRange(active, inactive);
                db.Schedules.AddRange(missed, beforeCutoff, recent, canceled, ofInactive, withSession);
                db.Sessions.Add(new Session
                {
                    Id = Guid.NewGuid(), ScheduleId = withSession.Id, ServicePurchaseId = active.Id, ConsultantId = active.ConsultantId, CandidateId = candidate, Status = SessionStatus.Open,
                    ScheduledStart = withSession.StartTime.AddHours(3), ScheduledEnd = withSession.EndTime.AddHours(3)
                });
                await db.SaveChangesAsync();
            }

            var cutoff = DateTime.UtcNow.AddDays(-2);
            var config = new SessionConfiguration { CountFromUtc = cutoff };
            int created, again;
            await using (var db = fresh()) created = await new SessionService(new SessionRepository(db), TimeProvider.System, config, new Rooms()).CloseDueAsync();
            await using (var db = fresh()) again = await new SessionService(new SessionRepository(db), TimeProvider.System, config, new Rooms()).CloseDueAsync();

            Assert.Equal((2, 0), (created, again));                                          // a falta criada e a sessão aberta antiga, fechada pelo caminho normal; repetir não cria de novo
            await using var check = fresh();
            var made = await check.Sessions.AsNoTracking().SingleAsync(x => x.ScheduleId == missed.Id);
            Assert.Equal((SessionStatus.NoShowBoth, "system"), (made.Status, made.OutcomeSetBy));
            Assert.NotNull(made.ClosedAt);
            Assert.Equal(1, await check.SessionEvents.AsNoTracking().CountAsync(x => x.SessionId == made.Id && x.Type == "Closed"));
            foreach (var untouched in new[] { beforeCutoff, recent, canceled, ofInactive })
                Assert.False(await check.Sessions.AsNoTracking().AnyAsync(x => x.ScheduleId == untouched.Id), $"{untouched.Id} não devia ter sessão");

            var reader = await new SessionOutcomeReader(check).GetByScheduleAsync([missed.Id, beforeCutoff.Id]);
            Assert.Equal(new ScheduleSessionOutcome(SessionStatus.NoShowBoth, true), reader[missed.Id]);
            Assert.False(reader.ContainsKey(beforeCutoff.Id));
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task A_primeira_sessao_completada_move_a_tratativa_da_compra_para_processo_ativo_com_historico_e_so_ela()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var connection = Guid.NewGuid();
            Tratativa Card(Guid? purchaseId, TratativaStage stage, bool bought = true)
            {
                var t = new Tratativa { Id = Guid.NewGuid(), ConnectionId = connection, ServicePurchaseId = purchaseId, Stage = stage };
                if (bought) t.StageHistory.Add(new TratativaStageChange { Id = Guid.NewGuid(), TratativaId = t.Id, ToStage = TratativaStage.CompraRealizada });
                return t;
            }
            Session Session(Guid purchaseId, SessionStatus status, bool closed) => new()
            {
                Id = Guid.NewGuid(), ScheduleId = Guid.NewGuid(), ServicePurchaseId = purchaseId, ConsultantId = Guid.NewGuid(), CandidateId = Guid.NewGuid(), Status = status,
                ScheduledStart = StartUtc, ScheduledEnd = StartUtc.AddHours(1), ClosedAt = closed ? StartUtc.AddHours(2) : null
            };
            var (done, noShow, open, already, canceled, manual) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var toMove = Card(done, TratativaStage.CompraRealizada);
            var backToContact = Card(Guid.NewGuid(), TratativaStage.Contatado);                 // voltou na primeira metade: também entra, o histórico tem a compra
            var noShowCard = Card(noShow, TratativaStage.CompraRealizada);
            var openCard = Card(open, TratativaStage.CompraRealizada);
            var alreadyCard = Card(already, TratativaStage.ProcessoSuspenso);
            var canceledCard = Card(canceled, TratativaStage.Cancelado);
            var manualCard = Card(null, TratativaStage.CompraRealizada);                        // sem compra vinculada (tratativa manual)
            await using (var db = fresh())
            {
                db.Connections.Add(new Connection { Id = connection });
                backToContact.ServicePurchaseId = Guid.NewGuid();
                db.Tratativas.AddRange(toMove, backToContact, noShowCard, openCard, alreadyCard, canceledCard, manualCard);
                db.Sessions.AddRange(Session(done, SessionStatus.Completed, true), Session(backToContact.ServicePurchaseId!.Value, SessionStatus.Completed, true), Session(noShow, SessionStatus.NoShowTalent, true),
                    Session(open, SessionStatus.Completed, false), Session(already, SessionStatus.Completed, true), Session(canceled, SessionStatus.Completed, true));
                await db.SaveChangesAsync();
            }

            int moved, again;
            await using (var db = fresh()) moved = await new SessionRepository(db).AdvanceTratativasOfCompletedAsync(DateTime.UtcNow, 200);
            await using (var db = fresh()) again = await new SessionRepository(db).AdvanceTratativasOfCompletedAsync(DateTime.UtcNow, 200);

            Assert.Equal((2, 0), (moved, again));
            await using var check = fresh();
            var stages = await check.Tratativas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Stage);
            Assert.Equal(TratativaStage.ProcessoAtivo, stages[toMove.Id]);
            Assert.Equal(TratativaStage.ProcessoAtivo, stages[backToContact.Id]);
            Assert.Equal(TratativaStage.CompraRealizada, stages[noShowCard.Id]);
            Assert.Equal(TratativaStage.CompraRealizada, stages[openCard.Id]);
            Assert.Equal(TratativaStage.ProcessoSuspenso, stages[alreadyCard.Id]);
            Assert.Equal(TratativaStage.Cancelado, stages[canceledCard.Id]);
            Assert.Equal(TratativaStage.CompraRealizada, stages[manualCard.Id]);
            var change = await check.TratativaStageChanges.AsNoTracking().SingleAsync(x => x.TratativaId == toMove.Id && x.ToStage == TratativaStage.ProcessoAtivo);
            Assert.Equal(TratativaStage.CompraRealizada, change.FromStage);
        }
        finally { await drop(); }
    }

    [PostgresFact]
    public async Task A_leitura_das_faltas_de_consultor_traz_so_a_falta_fechada_dentro_da_janela_com_o_nome()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            var consultant = new core.domain.Entities.Consultant { Id = Guid.NewGuid(), ProfileId = Guid.NewGuid(), Name = new PersonName { FirstName = "Carla", LastName = "Mendes" } };
            Session Session(SessionStatus status, DateTime? closedAt) => new()
            {
                Id = Guid.NewGuid(), ScheduleId = Guid.NewGuid(), ServicePurchaseId = Guid.NewGuid(), ConsultantId = consultant.Id, CandidateId = Guid.NewGuid(), Status = status,
                ScheduledStart = StartUtc, ScheduledEnd = StartUtc.AddHours(1), ClosedAt = closedAt
            };
            var now = DateTime.UtcNow;
            var recent = Session(SessionStatus.NoShowConsultant, now.AddDays(-2));
            var old = Session(SessionStatus.NoShowConsultant, now.AddDays(-40));
            var open = Session(SessionStatus.NoShowConsultant, null);
            var talentFault = Session(SessionStatus.NoShowTalent, now.AddDays(-1));
            await using (var db = fresh())
            {
                db.Consultants.Add(consultant);
                db.Sessions.AddRange(recent, old, open, talentFault);
                await db.SaveChangesAsync();
            }

            await using var check = fresh();
            var items = await new SessionHealthRepository(check).ListConsultantNoShowsSinceAsync(now.AddDays(-30), 500);

            var item = Assert.Single(items);
            Assert.Equal((recent.Id, consultant.Id, "Carla Mendes"), (item.SessionId, item.ConsultantId, item.ConsultantName));
        }
        finally { await drop(); }
    }

    private sealed class Rooms : core.domain.Interfaces.Infrastructure.ISessionRoomProvider
    {
        public List<string> Deleted { get; } = [];
        public Task<core.domain.Interfaces.Infrastructure.SessionRoomTicket> JoinAsync(Guid sessionId, string? currentMeetingId, SessionActor actor, CancellationToken ct = default)
            => Task.FromResult(new core.domain.Interfaces.Infrastructure.SessionRoomTicket("reuniao-1", "{}", "{}"));
        public Task DeleteAsync(string meetingId, CancellationToken ct = default)
        {
            Deleted.Add(meetingId);
            return Task.CompletedTask;
        }
    }

    [PostgresFact]
    public async Task Pelo_servico_uma_sessao_inteira_entra_conta_o_tempo_junto_e_o_job_fecha_como_realizada()
    {
        var (fresh, drop) = await CreateDatabaseAsync();
        try
        {
            Guid scheduleId, consultantProfile, talent;
            await using (var db = fresh()) (scheduleId, consultantProfile, talent) = await SeedAsync(db);

            var clock = new Clock();
            await using var context = fresh();
            var rooms = new Rooms();
            var service = new SessionService(new SessionRepository(context), clock, new SessionConfiguration(), rooms);

            // A sala grava a reunião sem contar presença; depois de fechada a sessão, o job a apaga.
            await service.OpenRoomAsync(scheduleId, consultantProfile);
            await service.OpenRoomAsync(scheduleId, talent);

            await service.SignalAsync(scheduleId, consultantProfile, PresenceSignal.Join);
            await service.SignalAsync(scheduleId, talent, PresenceSignal.Join);
            for (var half = 1; half <= 62; half++)      // 31 minutos de batimentos a cada 30 s
            {
                clock.Now = StartUtc.AddSeconds(half * 30);
                await service.SignalAsync(scheduleId, consultantProfile, PresenceSignal.Heartbeat);
                await service.SignalAsync(scheduleId, talent, PresenceSignal.Heartbeat);
            }

            clock.Now = StartUtc.AddMinutes(76);
            Assert.Equal(1, await service.CloseDueAsync());

            Assert.Equal((1, 0), await service.ReleaseRoomsAsync());
            Assert.Equal("reuniao-1", Assert.Single(rooms.Deleted));
            Assert.Equal((0, 0), await service.ReleaseRoomsAsync());

            await using var check = fresh();
            var stored = await check.Sessions.AsNoTracking().SingleAsync();
            Assert.Null(stored.ChimeMeetingId);
            Assert.Equal((31 * 60, SessionStatus.Completed, false, "system"), (stored.OverlapSeconds, stored.Status, stored.DropFlag, stored.OutcomeSetBy));
            Assert.Equal(["Closed", "Join", "Join"], (await check.SessionEvents.AsNoTracking().Select(e => e.Type).ToListAsync()).Order(StringComparer.Ordinal));
            Assert.Equal(0, await service.CloseDueAsync());
        }
        finally { await drop(); }
    }
}
