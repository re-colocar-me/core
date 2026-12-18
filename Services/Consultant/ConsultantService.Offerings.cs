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


        public override async Task<defaultReply> SetService(SetServiceRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _consultantServices.SetService(Guid.Parse(request.ServiceId), Guid.Parse(request.OwnerId), System.Enum.Parse<ServiceFormat>(request.Format), request.HasSessionCount ? request.SessionCount : null);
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

        public override async Task<defaultReply> RemoveService(SetServiceRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _consultantServices.RemoveService(Guid.Parse(request.ServiceId), Guid.Parse(request.OwnerId), System.Enum.Parse<ServiceFormat>(request.Format));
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

        public override async Task<defaultReply> GetProvidedServices(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var response = await _consultantServices.GetProvidedServices(Guid.Parse(request.OwnerId));
                var data = new GetProvidedServicesReply();

                data.Services.AddRange(response.OrderBy(x => x.ServiceItem!.Name)
                                               .Select(x => new service()
                                               {
                                                   Id = x.ServiceItem!.Id.ToString(),
                                                   Categoryname = x.ServiceItem.Category?.Name ?? string.Empty,
                                                   Name = x.ServiceItem.Name,
                                                   Description = x.ServiceItem.Description ?? string.Empty,
                                                   Offeringid = x.Id.ToString(),
                                                   Priceinlemoncoins = x.PriceInLemonCoins,
                                                   Format = x.Format.ToString(),
                                                   Sessioncount = x.SessionCount ?? 0,
                                                   // O item do catálogo continua ativo? Sem isto o campo ia sempre falso e o passo "Primeiro serviço" do Hoje nunca ficava Feito.
                                                   IsActive = x.ServiceItem.IsActive,
                                                   IsSystem = x.ServiceItem.IsSystem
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

        public override async Task<defaultReply> SetServicePrice(SetServicePriceRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _consultantServices.SetServicePrice(Guid.Parse(request.OwnerId), Guid.Parse(request.ServiceId), System.Enum.Parse<ServiceFormat>(request.Format), request.PriceInLemonCoins, request.HasSessionCount ? request.SessionCount : null);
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

        public override async Task<defaultReply> GetServicePriceHistory(GetServicePriceHistoryRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var history = await _consultantServices.GetServicePriceHistory(Guid.Parse(request.OwnerId), Guid.Parse(request.ServiceId), System.Enum.Parse<ServiceFormat>(request.Format));
                var data = new GetServicePriceHistoryReply();
                data.Entries.AddRange(history.Select(x => new priceHistoryEntry
                {
                    Price = x.Price,
                    EffectiveFrom = x.EffectiveFrom.ToString("O")
                }));
                reply.Data = Any.Pack(data);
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

        public override async Task<defaultReply> GetOfferingForPayment(OfferingIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var offering = await _consultantServices.GetOfferingForPayment(Guid.Parse(request.OfferingId))
                    ?? throw new ArgumentException("Oferta de serviço não encontrada.");

                if (offering.Consultant is null)
                    throw new ArgumentException("Consultor da oferta não encontrado.");

                reply.Data = Any.Pack(new GetOfferingForPaymentReply
                {
                    ConsultantProfileId = offering.Consultant.ProfileId.ToString(),
                    PriceInLemonCoins = offering.PriceInLemonCoins,
                    ServiceName = offering.ServiceItem?.Name ?? string.Empty
                });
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
