using core.domain.Auditing;
using core.domain.Configurations;
using core.domain.Entities;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using core.domain.Services;
using core.domain.Services.Conversations;
using core.domain.Services.Match;
using core.infrastructure;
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
using core.domain.Services.Journey;
using core.domain.Services.Leads;
using core.domain.Services.Notifications;
using core.domain.Services.Profiles;
using core.domain.Services.ResumeAnalysis;
using core.domain.Services.Reviews;
using core.domain.Services.Scheduling;
using core.infrastructure.Repositories.Conversations;
using core.infrastructure.Repositories.Erasure;
using core.infrastructure.Repositories.Journey;
using core.infrastructure.Repositories.Platform;
using core.infrastructure.Repositories.Profiles;
using core.infrastructure.Repositories.Reviews;
using core.infrastructure.Repositories.Scheduling;

namespace core.IoC.Modules;

/// <summary>O RabbitMQ (MassTransit) e o consumidor dos eventos da jornada. Vai por último: é a ordem em que os serviços de segundo plano sempre subiram.</summary>
public static class MessagingModule
{
    public static IServiceCollection AddMessagingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.RegisterMasstransit(configuration);
        services.AddHostedService<core.IoC.Messaging.JourneyEventsConsumer>();

        return services;
    }
}
