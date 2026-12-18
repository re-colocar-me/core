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
    public partial class TalentService : Talent.TalentBase
    {
        private IConsultantServices _services;
        private readonly IProfileService _profileService;
        private readonly ITalentServices _talentServices;
        private readonly IResumeSuggestionService _resumeSuggestionService;
        private readonly IScheduleService _scheduleService;
        private readonly ISwotAnalysisRepository _swotAnalysisRepository;
        private readonly ISkillGapAnalysisRepository _skillGapAnalysisRepository;
        private readonly ILinkedinSuggestionRepository _linkedinSuggestionRepository;
        private readonly IJourneyRecorder _journeyRecorder;
        private readonly IReviewService _reviewService;
        private readonly IMatchService _matchService;
        private readonly IConversationService _conversationService;
        private readonly IWelcomeVideoService? _welcomeVideos;

        /// <summary>
        /// O vídeo de boas-vindas APROVADO de cada consultor (docs/specs/video-boas-vindas-consultor.md, seção 10). É um enfeite da listagem: se a leitura falhar, a listagem segue SEM vídeo em vez de
        /// cair (o talento escolhe consultor do mesmo jeito).
        /// </summary>
        private async Task<Dictionary<Guid, PublicWelcomeVideo>> ApprovedVideosAsync(IReadOnlyCollection<Guid> consultantIds)
        {
            if (_welcomeVideos is null)
                return new Dictionary<Guid, PublicWelcomeVideo>();
            try { return await _welcomeVideos.GetApprovedForTalentsAsync(consultantIds); }
            catch (Exception) { return new Dictionary<Guid, PublicWelcomeVideo>(); }
        }

        private static welcomeVideo ToProto(PublicWelcomeVideo video) => new()
        {
            VideoKey = video.VideoKey, PosterKey = video.PosterKey, DurationSeconds = (double)video.DurationSeconds, Transcript = video.Transcript ?? string.Empty
        };

        public TalentService(IConsultantServices services, IProfileService profileService, ITalentServices talentServices, IResumeSuggestionService resumeSuggestionService, IScheduleService scheduleService, ISwotAnalysisRepository swotAnalysisRepository, ISkillGapAnalysisRepository skillGapAnalysisRepository, ILinkedinSuggestionRepository linkedinSuggestionRepository, IJourneyRecorder journeyRecorder, IReviewService reviewService, IMatchService matchService, IConversationService conversationService, IWelcomeVideoService? welcomeVideos = null)
        {
            _welcomeVideos = welcomeVideos;
            _conversationService = conversationService;
            _matchService = matchService;
            _reviewService = reviewService;
            _journeyRecorder = journeyRecorder;
            _services = services;
            _profileService = profileService;
            _talentServices = talentServices;
            _resumeSuggestionService = resumeSuggestionService;
            _scheduleService = scheduleService;
            _swotAnalysisRepository = swotAnalysisRepository;
            _skillGapAnalysisRepository = skillGapAnalysisRepository;
            _linkedinSuggestionRepository = linkedinSuggestionRepository;
        }
    }
}
