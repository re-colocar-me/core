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

    public partial class ConsultantService : Consultant.ConsultantBase
    {
        private IScheduleService _scheduleService;
        private IConsultantServices _consultantServices;
        private IResumeSuggestionService _resumeSuggestionService;
        private IConsultantServicesRepository _repository;

        public ConsultantService(IScheduleService scheduleService,
                                 IConsultantServices consultantServices,
                                 IResumeSuggestionService resumeSuggestionService,
                                 IConsultantServicesRepository repository)
        {
            _scheduleService = scheduleService;
            _consultantServices = consultantServices;
            _resumeSuggestionService = resumeSuggestionService;
            _repository = repository;
        }

    }


}
