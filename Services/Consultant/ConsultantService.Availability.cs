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

        public override async Task<defaultReply> SetAvailability(SetAvailabilityRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();

            try
            {
                await _scheduleService.SetAvailability(Guid.Parse(request.OwnerId),
                                                        request.Wday,
                                                        TimeOnly.Parse(request.Start),
                                                        TimeOnly.Parse(request.End),
                                                        Guid.Parse(request.ServiceId),
                                                        request.HasPriceOverrideInLemonCoins ? request.PriceOverrideInLemonCoins : null);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {

                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = ex.Message
                };

            }
            return reply;
        }

        public override async Task<defaultReply> GetAvailabiltyListByOwner(GetAvailabiltyListByOwnerRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var list = await _scheduleService.GetAvailabiltyListByOwner(Guid.Parse(request.OwnerId));

                reply.Statuscode = Constants.SuccessStatusCode;

                var groupedList = list.GroupBy(x => x.WeekDay);
                var data = new GetAvailabiltyListByOwnerReply();
                foreach (var item in groupedList)
                {
                    var newAvailability = new availability()
                    {
                        Weekday = item.Key
                    };
                    newAvailability.Items.AddRange(item.Select(x =>
                    {
                        var newItem = new availabilityitem()
                        {
                            Id = x.Id.ToString(),
                            Endtime = x.EndTime.ToString(),
                            Starttime = x.StartTime.ToString(),
                            Serviceid = x.ServiceId.ToString(),
                            Servicename = x.Service?.Name ?? string.Empty
                        };
                        if (x.PriceOverrideInLemonCoins.HasValue)
                            newItem.Priceoverrideinlemoncoins = x.PriceOverrideInLemonCoins.Value;
                        return newItem;
                    }));
                    data.Availabilies.Add(newAvailability);
                }

                reply.Data = Any.Pack(data);
            }
            catch (Exception ex)
            {

                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = ex.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> DeleteAvailability(DeleteAvailabilityRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _scheduleService.RemoveAvailability(Guid.Parse(request.Availabilityid), Guid.Parse(request.Ownerid));
                reply.Statuscode = Constants.SuccessStatusCode;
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

        public override async Task<defaultReply> SetSporadicAvailability(SetSporadicAvailabilityRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _scheduleService.SetSporadicAvailability(Guid.Parse(request.OwnerId),
                                                                DateOnly.Parse(request.Date),
                                                                TimeOnly.Parse(request.Start),
                                                                TimeOnly.Parse(request.End),
                                                                request.Reason,
                                                                Guid.Parse(request.ServiceId),
                                                                request.HasPriceOverrideInLemonCoins ? request.PriceOverrideInLemonCoins : null);
                reply.Statuscode = Constants.SuccessStatusCode;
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

        public override async Task<defaultReply> GetSporadicAvailabilityListByOwner(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var list = await _scheduleService.GetSporadicAvailabilityByOwner(Guid.Parse(request.OwnerId));
                var data = new GetSporadicAvailabilityListByOwnerReply();

                data.Items.AddRange(list.Select(x =>
                {
                    var newItem = new sporadicavailabilityitem()
                    {
                        Id = x.Id.ToString(),
                        Date = x.Date.ToString("yyyy-MM-dd"),
                        Starttime = x.StartTime.ToString(),
                        Endtime = x.EndTime.ToString(),
                        Reason = x.Reason ?? string.Empty,
                        Serviceid = x.ServiceId.ToString(),
                        Servicename = x.Service?.Name ?? string.Empty
                    };
                    if (x.PriceOverrideInLemonCoins.HasValue)
                        newItem.Priceoverrideinlemoncoins = x.PriceOverrideInLemonCoins.Value;
                    return newItem;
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

        public override async Task<defaultReply> DeleteSporadicAvailability(DeleteAvailabilityRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _scheduleService.RemoveSporadicAvailability(Guid.Parse(request.Availabilityid), Guid.Parse(request.Ownerid));
                reply.Statuscode = Constants.SuccessStatusCode;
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
    }


}
