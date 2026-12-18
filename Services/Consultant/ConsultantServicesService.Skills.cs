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


        public override async Task<defaultReply> SetCategorySkills(SetCategorySkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                _actorAccessor.Actor = request.ChangedBy;
                await _services.SetCategorySkills(Guid.Parse(request.CategoryId), request.SkillNames);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> SetServiceSkills(SetServiceSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                _actorAccessor.Actor = request.ChangedBy;
                await _services.SetServiceSkills(Guid.Parse(request.ServiceItemId), request.SkillNames);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> SearchSkills(SearchSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var skills = await _services.SearchSkills(request.Query);
                var data = new SearchSkillsReply();
                data.SkillNames.AddRange(skills.Select(x => x.Name));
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

        public override async Task<defaultReply> GetEffectiveServiceSkills(GetEffectiveServiceSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var skills = await _services.GetEffectiveServiceSkills(Guid.Parse(request.ServiceItemId));
                var data = new GetEffectiveServiceSkillsReply();
                data.SkillNames.AddRange(skills.Select(x => x.Name));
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

        public override async Task<defaultReply> SetConsultantSkills(SetConsultantSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _services.SetConsultantSkills(Guid.Parse(request.ConsultantProfileId), request.SkillNames);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> GetConsultantSkills(GetConsultantSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var skills = await _services.GetConsultantSkills(Guid.Parse(request.ConsultantProfileId));
                var data = new GetConsultantSkillsReply();
                data.SkillNames.AddRange(skills.Select(x => x.Name));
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

        public override async Task<defaultReply> GetServiceEligibility(GetConsultantSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var eligibility = await _services.GetServiceEligibility(Guid.Parse(request.ConsultantProfileId));
                var data = new GetServiceEligibilityReply
                {
                    MinimumSkillMatchPercentage = (double)(eligibility.Count > 0 ? eligibility[0].MinimumPercentage : await _services.GetMinimumSkillMatchPercentage())
                };
                data.Services.AddRange(eligibility.Select(x => new ServiceEligibilityItem
                {
                    ServiceId = x.ServiceId.ToString(),
                    Eligible = x.Eligible,
                    Percentage = (double)x.Match.Percentage,
                    MatchedSkills = { x.Match.Matched },
                    MissingSkills = { x.Match.Missing }
                }));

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

        public override async Task<defaultReply> SuggestSkills(GetConsultantSkillsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var suggestedSkills = await _resumeSuggestionService.SuggestSkillsAsync(Guid.Parse(request.ConsultantProfileId));
                var data = new SuggestSkillsReply();
                data.SuggestedSkills.AddRange(suggestedSkills);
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
    }
}
