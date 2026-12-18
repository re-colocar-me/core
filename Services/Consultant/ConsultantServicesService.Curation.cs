using core.domain;
using core.domain.Auditing;
using core.domain.Entities;
using core.domain.Interfaces.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace core.Services
{
    public partial class ConsultantServicesService
    {


        public override Task<defaultReply> GetCurationConfig(Empty request, ServerCallContext context)
            => GrpcSupport.Legacy(async reply =>
            {
                var minimumPercentage = await _services.GetMinimumSkillMatchPercentage();
                var data = new GetCurationConfigReply { MinimumSkillMatchPercentage = (double)minimumPercentage };
                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            });

        public override Task<defaultReply> SetCurationConfig(SetCurationConfigRequest request, ServerCallContext context)
            => GrpcSupport.Legacy(async reply =>
            {
                _actorAccessor.Actor = request.ChangedBy;
                await _services.SetMinimumSkillMatchPercentage((decimal)request.MinimumSkillMatchPercentage);
                reply.Statuscode = Constants.SuccessStatusCode;
            });
    }
}
