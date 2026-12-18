using core.domain.Auditing;
using core.domain.Configurations;
using core.domain.Entities;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using core.domain.Services.Conversations;
using core.domain.Services.Match;
using core.infrastructure;
using core.infrastructure.Auditing;
using core.infrastructure.ExternalServices.Facebook;
using core.infrastructure.ExternalServices.Linkedin;
using core.infrastructure.ExternalServices.Hermes;
using core.infrastructure.ExternalServices.Elasticsearch;
using core.Middleware;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using core.IoC.Messaging;
using core.domain.Services.Account;
using core.domain.Services.Journey;
using core.domain.Services.Notifications;
using core.domain.Services.Profiles;
using core.domain.Services.ResumeAnalysis;
using core.domain.Services.Scheduling;
using core.infrastructure.Repositories.Conversations;
using core.infrastructure.Repositories.Erasure;
using core.infrastructure.Repositories.Journey;
using core.infrastructure.Repositories.Profiles;
using core.infrastructure.Repositories.Scheduling;

namespace core.IoC.Modules;

/// <summary>O lado do talento: clientes de LinkedIn, Facebook e IA, jornada, tutoriais, análises (SWOT, skill gap, LinkedIn), sugestões de currículo e a exclusão de conta.</summary>
public static class TalentModule
{
    public static IServiceCollection AddTalentModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<ILinkedinClient, LinkedinClient>();
        services.AddTransient<IFacebookClient, FacebookClient>();
        services.AddTransient<IAiTextClient, HermesAgentClient>();
        services.AddTransient<IReturnNoticeRepository, ReturnNoticeRepository>();
        services.AddTransient<IReturnNoticeService, ReturnNoticeService>();
        services.AddTransient<ITalentRepository, TalentRepository>();
        services.AddTransient<ITutorialRepository, TutorialRepository>();
        services.AddTransient<IJourneyRepository, JourneyRepository>();
        services.AddTransient<ISwotAnalysisRepository, SwotAnalysisRepository>();
        services.AddTransient<ISkillGapAnalysisRepository, SkillGapAnalysisRepository>();
        services.AddTransient<ILinkedinSuggestionRepository, LinkedinSuggestionRepository>();
        services.AddTransient<IAccountErasureRepository, AccountErasureRepository>();
        services.AddTransient<IPersonalDocumentsEraser, PersonalDocumentsEraser>();
        services.AddTransient<AccountErasureService>();
        services.AddTransient<ITalentServices, TalentServices>();
        services.AddTransient<IResumeSuggestionService, ResumeSuggestionService>();
        services.AddTransient<ITutorialService, TutorialService>();
        services.AddTransient<IJourneyService, JourneyService>();
        services.AddTransient<IJourneyRecorder, JourneyRecorder>();

        return services;
    }
}
