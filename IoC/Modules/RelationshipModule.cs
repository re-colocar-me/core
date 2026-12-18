using core.domain.Auditing;
using core.domain.Configurations;
using core.domain.Entities;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using core.domain.Services.Conversations;
using core.domain.Services.Match;
using core.infrastructure.Auditing;
using core.infrastructure.ExternalServices.Facebook;
using core.infrastructure.ExternalServices.Linkedin;
using core.infrastructure.ExternalServices.Hermes;
using core.infrastructure.ExternalServices.Elasticsearch;
using core.infrastructure.Repositories;
using core.Middleware;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using core.IoC.Messaging;
using core.domain.Services.Account;
using core.domain.Services.Journey;
using core.domain.Services.Leads;
using core.domain.Services.Notifications;
using core.domain.Services.Profiles;
using core.domain.Services.ResumeAnalysis;
using core.domain.Services.Reviews;
using core.domain.Services.Scheduling;
using core.infrastructure.Repositories.Conversations;
using core.infrastructure.Repositories.Journey;
using core.infrastructure.Repositories.Platform;
using core.infrastructure.Repositories.Profiles;
using core.infrastructure.Repositories.Reviews;
using core.infrastructure.Repositories.Scheduling;

namespace core.IoC.Modules;

/// <summary>A relação entre os dois lados: agenda, avaliações, match, a ponte (conversas, convites, público, moderação e avisos), os trabalhos de segundo plano da ponte e a sessão em vídeo.</summary>
public static class RelationshipModule
{
    public static IServiceCollection AddRelationshipModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<IScheduleRepository, ScheduleRepository>();
        services.AddTransient<IScheduleService, ScheduleService>();
        services.AddTransient<IReviewRepository, ReviewRepository>();
        services.AddTransient<IReviewService, ReviewService>();
        services.AddTransient<IMatchRepository, MatchRepository>();
        // A seção Match só muda o que estiver nela (os padrões da spec valem para o resto). Match:WelcomeVideoEnabled liga os 5 pontos do vídeo de boas-vindas (desligado por padrão).
        services.AddSingleton(configuration.GetSection("Match").Get<MatchConfiguration>() ?? new MatchConfiguration());
        services.AddTransient<IMatchService, MatchService>();
        // A ponte talento-consultor (docs/specs/ponte-talento-consultor.md): conversas, aceite que cria a conexão, e o job que expira as sem resposta.
        services.AddTransient<IConversationRepository, ConversationRepository>();
        services.AddTransient<IConversationConnections, ConsultantServicesConversationConnections>();
        services.AddTransient<IConversationService, ConversationService>();
        services.AddTransient<IAudienceRepository, AudienceRepository>();
        services.AddTransient<IAudienceService, AudienceService>();
        services.AddTransient<IInviteRepository, InviteRepository>();
        services.AddTransient<IInviteService, InviteService>();
        services.AddTransient<IModerationRepository, ModerationRepository>();
        services.AddTransient<IModerationService, ModerationService>();
        // Um só publicador (uma só conexão com o RabbitMQ) para todos os avisos do core: o do convite e os das conversas.
        services.AddSingleton<core.infrastructure.Publishers.RabbitNotificationPublisher>();
        services.AddSingleton<IInviteNoticePublisher>(sp => sp.GetRequiredService<core.infrastructure.Publishers.RabbitNotificationPublisher>());
        services.AddSingleton<INotificationPublisher>(sp => sp.GetRequiredService<core.infrastructure.Publishers.RabbitNotificationPublisher>());
        services.AddTransient<IConversationNoticeService, ConversationNoticeService>();
        services.AddTransient<IInviteNoticeService, InviteNoticeService>();
        services.AddHostedService<core.IoC.ConversationExpirationJob>();
        services.AddHostedService<core.IoC.InviteNoticeJob>();
        services.AddHostedService<core.IoC.ConversationNoticeJob>();
        // A sessão em vídeo (docs/specs/sessao-em-video-e-chat.md): desligada por padrão (Sessions:Enabled).
        core.IoC.SessionRegistration.AddVideoSessions(services, configuration);
        services.AddHostedService<core.IoC.ConversationRetentionJob>();

        return services;
    }
}
