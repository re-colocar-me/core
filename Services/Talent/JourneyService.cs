using System.Globalization;
using core.domain;
using core.domain.Entities;
using core.domain.Enums;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using core.domain.Services;
using Grpc.Core;
using core.domain.Services.Journey;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// RPCs do estado da jornada (docs/specs/estado-historico-jornada-talent.md, seção 6). As gravações montam o evento
    /// correspondente (produtor <c>core</c>) e o aplicam no mesmo pedido, sem passar pela fila.
    /// </summary>
    public class JourneyService : Journey.JourneyBase
    {
        private const string Producer = "core";

        /// <summary>Teto de perfis por chamada de <c>GetSearchStatuses</c>.</summary>
        public const int MaxStatusBatch = 500;

        private readonly IJourneyService _journey;
        private readonly TimeProvider _time;
        private readonly IProfileRepository _profiles;
        private readonly IConsultantServices? _consultants;
        private readonly IReturnNoticeService? _returnNotice;

        // `consultants` e `returnNotice` são opcionais só para os testes do estado da jornada, que não tocam o CRM do consultor; no serviço, a injeção sempre os fornece.
        public JourneyService(IJourneyService journey, TimeProvider time, IProfileRepository profiles, IConsultantServices? consultants = null, IReturnNoticeService? returnNotice = null)
        {
            _journey = journey;
            _time = time;
            _profiles = profiles;
            _consultants = consultants;
            _returnNotice = returnNotice;
        }

        public override Task<defaultReply> GetSearchStatuses(SearchStatusesRequest request, ServerCallContext context)
            => Run(async () =>
            {
                if (request.ProfileIds.Count == 0)
                    throw new ArgumentException("Informe ao menos um profileId.");
                if (request.ProfileIds.Count > MaxStatusBatch)
                    throw new ArgumentException($"No máximo {MaxStatusBatch} perfis por chamada.");

                var ids = request.ProfileIds.Select(x => ParseGuid(x, "profileId")).Distinct().ToList();
                var statuses = await _journey.GetSearchStatusesAsync(ids);
                var names = (await _profiles.GetByIdsAsync(ids)).ToDictionary(x => x.Id, x => x.Name?.FullName ?? string.Empty);

                var reply = new SearchStatusesReply();
                reply.Items.AddRange(statuses.Select(x => new SearchStatusItem
                {
                    ProfileId = x.ProfileId.ToString(),
                    Status = x.Status is { } status and not JourneyCycleStatus.Superseded ? Status(status) : "none",
                    CycleNumber = x.CycleNumber,
                    Name = names.GetValueOrDefault(x.ProfileId, string.Empty),
                    CycleStartedAt = Iso(x.StartedAt),
                    CyclePausedAt = Iso(x.PausedAt),
                    CycleResumedAt = Iso(x.ResumedAt)
                }));
                return reply;
            });

        public override Task<defaultReply> GetJourneyState(JourneyProfileRequest request, ServerCallContext context)
            => Run(async () => await StateAsync(ParseGuid(request.ProfileId, "profileId")));

        public override Task<defaultReply> EnsureJourneyCycle(JourneyProfileRequest request, ServerCallContext context)
            => Run(async () =>
            {
                var profileId = ParseGuid(request.ProfileId, "profileId");
                await _journey.EnsureCycleAsync(profileId, _time.GetUtcNow().UtcDateTime);
                return await StateAsync(profileId);
            });

        public override Task<defaultReply> SetJourneySituation(SetJourneySituationRequest request, ServerCallContext context)
            => Run(() => ApplyThenStateAsync(request.ProfileId, request.EventId, JourneyEventType.SituationAnswered, ValidAnswer(request)));

        /// <summary>A troca da resposta: vale a troca (e não a primeira resposta), só com ciclo aberto, e deixa a data do passo 1 como estava.</summary>
        public override Task<defaultReply> ChangeJourneySituation(SetJourneySituationRequest request, ServerCallContext context)
            => Run(() => ApplyThenStateAsync(request.ProfileId, request.EventId, JourneyEventType.SituationChanged, ValidAnswer(request)));

        private static JourneyEventData ValidAnswer(SetJourneySituationRequest request)
        {
            var situation = request.Situation?.Trim() ?? string.Empty;
            if (!JourneyNames.Situations.Contains(situation))
                throw new ArgumentException($"Situação inválida: '{request.Situation}'.");

            var timeSince = request.TimeSinceLayoff?.Trim() ?? string.Empty;
            if (situation == "desligado")
            {
                if (!JourneyNames.TimeSinceLayoff.Contains(timeSince))
                    throw new ArgumentException($"Faixa de tempo desde o desligamento inválida: '{request.TimeSinceLayoff}'.");
            }
            else
            {
                timeSince = string.Empty;
            }

            return new JourneyEventData { Situation = situation, TimeSinceLayoff = timeSince.Length == 0 ? null : timeSince };
        }

        public override Task<defaultReply> PauseSearch(JourneyActionRequest request, ServerCallContext context)
            => Run(() => ApplyThenStateAsync(request.ProfileId, request.EventId, JourneyEventType.SearchPaused, null));

        public override Task<defaultReply> ResumeSearch(JourneyActionRequest request, ServerCallContext context)
            => Run(() => ApplyThenStateAsync(request.ProfileId, request.EventId, JourneyEventType.SearchResumed, null));

        public override Task<defaultReply> ConfirmRecolocation(ConfirmRecolocationRequest request, ServerCallContext context)
            => Run(async () =>
            {
                var outcomeType = request.OutcomeType?.Trim() ?? string.Empty;
                if (!JourneyNames.OutcomeTypes.Contains(outcomeType))
                    throw new ArgumentException($"Tipo de desfecho inválido: '{request.OutcomeType}'.");

                DateTime? outcomeDate = null;
                if (!string.IsNullOrWhiteSpace(request.OutcomeDate))
                {
                    if (!DateTime.TryParse(request.OutcomeDate, CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                        throw new ArgumentException($"Data do desfecho inválida: '{request.OutcomeDate}'.");
                    // A data é aproximada e declarada pela pessoa; só se recusa o que está claramente no futuro.
                    if (parsed > _time.GetUtcNow().UtcDateTime.AddDays(1))
                        throw new ArgumentException("A data do desfecho não pode estar no futuro.");
                    outcomeDate = parsed;
                }

                var state = await ApplyThenStateAsync(request.ProfileId, request.EventId, JourneyEventType.RecolocationConfirmed,
                    new JourneyEventData { OutcomeType = outcomeType, OutcomeDate = outcomeDate, AreaChange = request.AreaChange });

                // D6.8: a confirmação move sozinhos, sem aviso, os cartões do talento que estão em Processo Finalizado para Recolocados no CRM do consultor. Se isto falhar a recolocação
                // continua registrada (é o que importa à pessoa); o cartão fica onde estava e o próximo registro o move, porque a operação é idempotente.
                if (_consultants is not null)
                {
                    try { await _consultants.MarcarRecolocado(ParseGuid(request.ProfileId, "profileId")); }
                    catch (Exception) { /* ver o comentário acima */ }
                }
                // A nova busca terminou: some a marca "Voltou a buscar" dos cartões (RA.7). Também sem derrubar a confirmação.
                if (_returnNotice is not null)
                {
                    try { await _returnNotice.ClearMarksAsync(ParseGuid(request.ProfileId, "profileId")); }
                    catch (Exception) { /* a marca some na próxima confirmação */ }
                }
                return state;
            });

        public override Task<defaultReply> StartNewCycle(StartNewCycleRequest request, ServerCallContext context)
            => Run(async () =>
            {
                var profileId = ParseGuid(request.ProfileId, "profileId");
                var origin = request.Origin?.Trim().ToLowerInvariant() switch
                {
                    "continue_searching" => JourneyCycleOrigin.ContinueSearching,
                    "reactivation" => JourneyCycleOrigin.Reactivation,
                    _ => throw new ArgumentException($"Origem inválida: '{request.Origin}' (use continue_searching ou reactivation).")
                };

                await _journey.StartNewCycleAsync(profileId, origin, _time.GetUtcNow().UtcDateTime);
                var state = await StateAsync(profileId);

                // RA.5 a RA.8: com o consentimento da pessoa, avisa (uma vez, só no app) os consultores listados que têm compra e processo. Sem consentimento ninguém é avisado. Se falhar,
                // a nova busca já está aberta (é o que importa) e o aviso simplesmente não sai.
                if (_returnNotice is not null && request.NoticeConsultantIds.Count > 0)
                {
                    try
                    {
                        var consented = request.NoticeConsultantIds.Select(x => ParseGuid(x, "noticeConsultantIds")).Distinct().ToList();
                        var names = await _profiles.GetByIdsAsync([profileId]);
                        var display = domain.Services.Reviews.ReviewRules.AuthorDisplayName(names.FirstOrDefault()?.Name);
                        await _returnNotice.NoticeAsync(profileId, display, consented, state.Cycle?.Number ?? 0, _time.GetUtcNow().UtcDateTime);
                    }
                    catch (Exception) { /* ver o comentário acima */ }
                }
                return state;
            });

        public override Task<defaultReply> ListReturnNotifiable(JourneyProfileRequest request, ServerCallContext context)
            => Run(async () =>
            {
                var profileId = ParseGuid(request.ProfileId, "profileId");
                var reply = new ListReturnNotifiableReply { ConsentTextVersion = domain.Services.Journey.ReturnNoticeService.ConsentTextVersion };
                if (_returnNotice is not null)
                    reply.Consultants.AddRange((await _returnNotice.ListNotifiableAsync(profileId)).Select(x => new ReturnNotifiableConsultant { ProfileId = x.ProfileId.ToString(), DisplayName = x.DisplayName }));
                return reply;
            });

        // ------------------------------------------------------------------

        private async Task<JourneyStateReply> ApplyThenStateAsync(string profileIdText, string eventIdText, JourneyEventType type, JourneyEventData? data)
        {
            var profileId = ParseGuid(profileIdText, "profileId");
            var eventId = string.IsNullOrWhiteSpace(eventIdText) ? Guid.NewGuid() : ParseGuid(eventIdText, "eventId");

            var result = await _journey.ApplyAsync(new JourneyEvent
            {
                EventId = eventId,
                Type = type,
                ProfileId = profileId,
                OccurredAt = _time.GetUtcNow().UtcDateTime,
                Producer = Producer,
                Data = data
            });

            // Duplicate: o mesmo pedido repetido (mesmo eventId) é sucesso. Ignored: a ação já estava feita (pausar quem já está em pausa).
            if (result == JourneyApplyResult.NoOpenCycle)
                throw new InvalidOperationException("A pessoa não tem um ciclo aberto na jornada.");

            return await StateAsync(profileId);
        }

        private async Task<JourneyStateReply> StateAsync(Guid profileId)
        {
            var cycles = await _journey.GetCyclesAsync(profileId);
            var reply = new JourneyStateReply { HasCycle = cycles.Count > 0 };
            if (cycles.Count == 0)
                return reply;

            var shown = cycles.FirstOrDefault(x => x.IsOpen) ?? cycles[0];
            reply.Cycle = MapCycle(shown);
            reply.IsOpen = shown.IsOpen;
            if (shown.IsOpen)
            {
                reply.WeekOfSearch = shown.WeekOfSearch(_time.GetUtcNow().UtcDateTime);
                if (shown.CurrentStep is { } current)
                {
                    reply.CurrentStep = JourneyNames.Of(current.StepKey);
                    reply.CurrentStepSince = Iso(current.BecameCurrentAt);
                }
            }
            reply.History.AddRange(cycles.Select(c => new JourneyCycleSummary
            {
                Number = c.Number,
                Origin = Origin(c.Origin),
                Status = Status(c.Status),
                StartedAt = Iso(c.StartedAt),
                ClosedAt = Iso(c.ClosedAt),
                OutcomeType = c.OutcomeType ?? string.Empty,
                OutcomeDate = Iso(c.OutcomeDate),
                HasAreaChange = c.AreaChange.HasValue,
                AreaChange = c.AreaChange ?? false
            }));
            return reply;
        }

        private static JourneyCycleState MapCycle(JourneyCycle c)
        {
            var state = new JourneyCycleState
            {
                Id = c.Id.ToString(),
                Number = c.Number,
                Origin = Origin(c.Origin),
                Status = Status(c.Status),
                StartedAt = Iso(c.StartedAt),
                PausedAt = Iso(c.PausedAt),
                ResumedAt = Iso(c.ResumedAt),
                Situation = c.Situation ?? string.Empty,
                TimeSinceLayoff = c.TimeSinceLayoff ?? string.Empty,
                OutcomeType = c.OutcomeType ?? string.Empty,
                OutcomeDate = Iso(c.OutcomeDate),
                HasAreaChange = c.AreaChange.HasValue,
                AreaChange = c.AreaChange ?? false,
                ClosedAt = Iso(c.ClosedAt)
            };
            state.Steps.AddRange(c.Steps.OrderBy(s => s.StepKey).Select(s => new JourneyStepState
            {
                StepKey = JourneyNames.Of(s.StepKey),
                BecameCurrentAt = Iso(s.BecameCurrentAt),
                CompletedAt = Iso(s.CompletedAt),
                Inherited = s.Inherited,
                Count = s.Count,
                StartedAt = Iso(s.StartedAt)
            }));
            return state;
        }

        private static string Iso(DateTime? value) => value is { } v ? v.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : string.Empty;

        private static string Origin(JourneyCycleOrigin origin) => origin switch
        {
            JourneyCycleOrigin.FirstAccess => "first_access",
            JourneyCycleOrigin.ContinueSearching => "continue_searching",
            _ => "reactivation"
        };

        private static string Status(JourneyCycleStatus status) => status switch
        {
            JourneyCycleStatus.Active => "active",
            JourneyCycleStatus.Paused => "paused",
            JourneyCycleStatus.Recolocated => "recolocated",
            _ => "superseded"
        };

        private static Guid ParseGuid(string? text, string field)
            => Guid.TryParse(text, out var id) && id != Guid.Empty
                ? id
                : throw new ArgumentException($"{field} inválido.");

        /// <summary>O padrão do projeto: nunca lança para o cliente; erro vira <c>statuscode</c> de falha com a mensagem.</summary>
        private static async Task<defaultReply> Run<T>(Func<Task<T>> action) where T : Google.Protobuf.IMessage
        {
            var reply = new defaultReply();
            try
            {
                reply.Data = Any.Pack(await action());
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }
    }
}
