using core.domain;
using core.domain.Auditing;
using core.domain.Entities;
using core.domain.Interfaces.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace core.Services
{
    public partial class ConsultantServicesService : ConsultantServices.ConsultantServicesBase
    {
        private IConsultantServiceServices _services;
        private readonly ICurrentActorAccessor _actorAccessor;
        private readonly IResumeSuggestionService _resumeSuggestionService;

        public ConsultantServicesService(IConsultantServiceServices services, ICurrentActorAccessor actorAccessor, IResumeSuggestionService resumeSuggestionService)
        {
            _services = services;
            _actorAccessor = actorAccessor;
            _resumeSuggestionService = resumeSuggestionService;
        }
    }
}
