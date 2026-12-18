using core.domain;
using core.domain.Entities;
using core.domain.Enums;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using core.domain.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using core.domain.Services.Profiles;

namespace core.Services
{
    public partial class TalentService
    {


        // docs/specs/compra-agendamento-servico-consultor.md
        public override async Task<defaultReply> CreateServicePurchase(CreateServicePurchaseRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var offeringId = Guid.Parse(request.OfferingId);
                var offering = await _services.GetOfferingForPayment(offeringId)
                    ?? throw new ArgumentException("Oferta de serviço não encontrada.");

                if (offering.ConsultantId != Guid.Parse(request.ConsultantId))
                    throw new ArgumentException("Esta oferta não pertence ao consultor informado.");

                // A primeira conversa grátis (item de sistema) não se compra por conta própria: só depois de o talento aceitar a proposta do consultor, e uma vez por par.
                var isFirstConversation = offering.ServiceItem?.IsSystem == true;
                if (isFirstConversation)
                    await _conversationService.EnsureCanBuyFirstConversationAsync(Guid.Parse(request.CandidateId), offering.ConsultantId);

                var totalSessions = offering.Format == ServiceFormat.Package ? (offering.SessionCount ?? 1) : 1;
                var unitPrice = totalSessions > 0 ? offering.PriceInLemonCoins / totalSessions : offering.PriceInLemonCoins;

                var purchase = await _scheduleService.CreateServicePurchase(
                    Guid.Parse(request.CandidateId),
                    request.CandidateFirstName,
                    request.CandidateLastName,
                    request.HasCandidateEmail ? request.CandidateEmail : null,
                    request.HasCandidatePictureUrl ? request.CandidatePictureUrl : null,
                    offering.ConsultantId,
                    offeringId,
                    offering.ServiceItem?.Name ?? string.Empty,
                    offering.Format,
                    totalSessions,
                    unitPrice,
                    offering.PriceInLemonCoins,
                    Guid.Parse(request.WalletDebitTransactionId),
                    isFirstConversation);

                // Sem passo associado na tabela 3.2: fica no registro de eventos da jornada, sem mudar o estado.
                await _journeyRecorder.RecordAsync(Guid.Parse(request.CandidateId), JourneyEventType.ServicePurchased);

                reply.Data = Any.Pack(new CreateServicePurchaseReply { Id = purchase.Id.ToString(), TotalSessions = purchase.TotalSessions });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> ListMyServicePurchases(CandidateIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var purchases = await _scheduleService.GetServicePurchasesForCandidate(Guid.Parse(request.CandidateId));
                var data = new ListMyServicePurchasesReply();
                data.Items.AddRange(await BuildServicePurchaseEntries(purchases));
                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> ListServicePurchasesForConsultant(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var purchases = await _scheduleService.GetServicePurchasesForConsultant(Guid.Parse(request.OwnerId));
                var data = new ListServicePurchasesForConsultantReply();
                data.Items.AddRange(await BuildServicePurchaseEntries(purchases));
                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        private async Task<List<servicePurchaseEntry>> BuildServicePurchaseEntries(List<ServicePurchase> purchases)
        {
            var consultantIds = purchases.Select(x => x.ConsultantId).Distinct().ToList();
            var consultants = new Dictionary<Guid, core.domain.Entities.Consultant>();
            foreach (var id in consultantIds)
            {
                var consultant = await _services.GetConsultantById(id);
                if (consultant is not null)
                    consultants[id] = consultant;
            }

            // O andamento do processo é o estágio da tratativa do consultor ligada à compra (vazio se a compra não tem tratativa).
            var stages = await _scheduleService.GetTratativaStagesByPurchase(purchases.Select(x => x.Id));

            var entries = new List<servicePurchaseEntry>();
            foreach (var purchase in purchases)
            {
                var usedSessions = await _scheduleService.CountUsedSessions(purchase.Id);
                entries.Add(new servicePurchaseEntry
                {
                    Id = purchase.Id.ToString(),
                    ConsultantId = purchase.ConsultantId.ToString(),
                    ConsultantName = consultants.TryGetValue(purchase.ConsultantId, out var consultant) ? consultant.Name.FullName : string.Empty,
                    CandidateName = purchase.Candidate.Name.FullName,
                    OfferingId = purchase.OfferingId.ToString(),
                    ServiceName = purchase.ServiceName,
                    Format = purchase.Format.ToString(),
                    TotalSessions = purchase.TotalSessions,
                    UsedSessions = usedSessions,
                    UnitPriceInLemonCoins = purchase.UnitPriceInLemonCoins,
                    TotalPriceInLemonCoins = purchase.TotalPriceInLemonCoins,
                    PurchasedAt = purchase.PurchasedAt.ToString("O"),
                    Status = purchase.Status.ToString(),
                    ProcessStage = stages.TryGetValue(purchase.Id, out var stage) ? stage.ToString() : string.Empty
                });
            }
            return entries;
        }

        // Box de agendamentos do candidato no Feed (ajuste pedido pelo usuário) — Schedule não
        // guarda ConsultantId direto, resolvido via ServicePurchase.ConsultantId de cada agendamento.
        public override async Task<defaultReply> ListMySchedules(CandidateIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var candidateId = Guid.Parse(request.CandidateId);
                var schedules = await _scheduleService.GetSchedulesForCandidate(candidateId);
                var purchases = await _scheduleService.GetServicePurchasesForCandidate(candidateId);
                var consultantIdByPurchaseId = purchases.ToDictionary(x => x.Id, x => x.ConsultantId);

                var consultants = new Dictionary<Guid, core.domain.Entities.Consultant>();
                foreach (var consultantId in purchases.Select(x => x.ConsultantId).Distinct())
                {
                    var consultant = await _services.GetConsultantById(consultantId);
                    if (consultant is not null)
                        consultants[consultantId] = consultant;
                }

                var data = new ListMySchedulesReply();
                data.Schedules.AddRange(schedules.Select(x =>
                {
                    var consultantName = string.Empty;
                    if (x.ServicePurchaseId.HasValue
                        && consultantIdByPurchaseId.TryGetValue(x.ServicePurchaseId.Value, out var consultantId)
                        && consultants.TryGetValue(consultantId, out var consultant))
                        consultantName = consultant.Name.FullName;

                    return new myScheduleEntry
                    {
                        Id = x.Id.ToString(),
                        ConsultantName = consultantName,
                        DateTime = $"{x.StartTime:t} - {x.EndTime:t}",
                        Date = x.StartTime.ToString("yyyy-MM-dd"),
                        Subject = x.Subject ?? string.Empty,
                        Status = x.Status.ToString()
                    };
                }));

                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> GetBookedDatesForAvailability(AvailabilityIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var dates = await _scheduleService.GetBookedDatesForAvailability(Guid.Parse(request.AvailabilityId));

                var data = new GetBookedDatesForAvailabilityReply();
                data.Dates.AddRange(dates.Select(x => x.ToString("yyyy-MM-dd")));

                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> ScheduleServiceSession(ScheduleServiceSessionRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                DateOnly? weeklyDate = request.HasWeeklyDate ? DateOnly.Parse(request.WeeklyDate) : null;

                var schedule = await _scheduleService.ScheduleServiceSession(
                    Guid.Parse(request.ServicePurchaseId),
                    Guid.Parse(request.CandidateId),
                    request.HasSourceAvailabilityId ? Guid.Parse(request.SourceAvailabilityId) : null,
                    weeklyDate,
                    request.HasSourceSporadicAvailabilityId ? Guid.Parse(request.SourceSporadicAvailabilityId) : null);

                reply.Data = Any.Pack(new ScheduleServiceSessionReply { ScheduleId = schedule.Id.ToString() });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> GetServicePurchaseCancellationPreview(ServicePurchaseIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var id = Guid.Parse(request.Id);
                // Levanta ArgumentException ("já cancelada") se a compra já foi estornada — barra
                // reestorno por retry/duplo clique (a RPC de estorno parcial não marca o grupo de
                // transações como Reversed, então essa checagem em GetServicePurchaseCancellationPreview
                // é o único guard contra chamar /cancel duas vezes).
                var preview = await _scheduleService.GetServicePurchaseCancellationPreview(id);

                reply.Data = Any.Pack(new GetServicePurchaseCancellationPreviewReply
                {
                    UnusedSessions = preview.UnusedSessions,
                    UnitPriceInLemonCoins = preview.UnitPriceInLemonCoins,
                    GrossAmountToRefundLemonCoins = preview.GrossAmountToRefundLemonCoins,
                    WalletDebitTransactionId = preview.WalletDebitTransactionId.ToString()
                });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> MarkServicePurchaseCanceled(ServicePurchaseIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _scheduleService.MarkServicePurchaseCanceled(Guid.Parse(request.Id));
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }
    }
}
