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


        public override async Task<defaultReply> GetCurationConfig(Empty request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var minimumPercentage = await _services.GetMinimumSkillMatchPercentage();
                var data = new GetCurationConfigReply { MinimumSkillMatchPercentage = (double)minimumPercentage };
                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> SetCurationConfig(SetCurationConfigRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                _actorAccessor.Actor = request.ChangedBy;
                await _services.SetMinimumSkillMatchPercentage((decimal)request.MinimumSkillMatchPercentage);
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
