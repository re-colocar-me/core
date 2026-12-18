using core.domain;
using core.domain.Entities;
using core.domain.Enums;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using core.domain.Services.Profiles;

namespace core.Services
{
    public partial class ConsultantService
    {


        public override async Task<defaultReply> GetSchedules(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var response = await _scheduleService.GetSchedule(Guid.Parse(request.OwnerId));
                var data = new GetScheduleReply();

                data.Schedules.AddRange(response.Select(x => new schedule()
                {
                    Id = x.Id.ToString(),
                    // proto3 string não aceita null — Recipient.PictureUrl é opcional (nem toda
                    // ServicePurchase.Candidate tem foto), achado real ao testar o fluxo de
                    // compra/agendamento ponta-a-ponta (docs/specs/compra-agendamento-servico-consultor.md).
                    Candidate = new candidate()
                    {
                        Name = x.Recipient.Name?.FullName ?? string.Empty,
                        PictureUrl = x.Recipient.PictureUrl ?? string.Empty,
                        TelephoneCountryCode = x.Recipient.Telephone?.CountryCode ?? string.Empty,
                        TelephoneAreaCode = x.Recipient.Telephone?.AreaCode ?? string.Empty,
                        TelephoneNumber = x.Recipient.Telephone?.Number ?? string.Empty
                    },
                    DateTime = $"{x.StartTime.ToString("t")} - {x.EndTime.ToString("t")}",
                    Date = x.StartTime.ToString("yyyy-MM-dd"),
                    Notes = x.Notes ?? string.Empty,
                    Status = x.Status.ToString(),
                    Subject = x.Subject ?? string.Empty,
                }));

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> CancelSchedule(ChangeScheduleStatusRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var scheduleIds = request.IdList.Select(x => Guid.Parse(x));
                foreach (var id in scheduleIds)
                    await _scheduleService.UpdateStatus(id, ScheduleStatus.Canceled);

                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> ConfirmSchedule(ChangeScheduleStatusRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var scheduleIds = request.IdList.Select(x => Guid.Parse(x));
                foreach (var id in scheduleIds)
                    await _scheduleService.UpdateStatus(id, ScheduleStatus.Confirmed);

                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error
                {
                    Message = e.Message
                };
            }
            return reply;
        }
    }


}
