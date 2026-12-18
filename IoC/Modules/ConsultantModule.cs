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
using core.infrastructure.Repositories;
using core.Middleware;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using core.IoC.Messaging;
using core.domain.Services.Account;
using core.domain.Services.Journey;
using core.domain.Services.Leads;
using core.domain.Services.Profiles;
using core.domain.Services.Reviews;
using core.domain.Services.Scheduling;
using core.infrastructure.Repositories.Conversations;
using core.infrastructure.Repositories.Erasure;
using core.infrastructure.Repositories.Journey;
using core.infrastructure.Repositories.Platform;
using core.infrastructure.Repositories.Profiles;
using core.infrastructure.Repositories.Scheduling;

namespace core.IoC.Modules;

/// <summary>O lado do consultor: catálogo e ofertas, leads, exclusão de conta, vídeo de boas-vindas e vitrine pública. <paramref name="hostConfiguration"/> é a configuração do host (<c>builder.Configuration</c>), que o publicador da vitrine lê; <paramref name="configuration"/> é a montada no Program.cs.</summary>
public static class ConsultantModule
{
    public static IServiceCollection AddConsultantModule(this IServiceCollection services, IConfiguration configuration, IConfiguration hostConfiguration)
    {
        services.AddTransient<IConsultantServicesRepository, ConsultantServicesRepository>();
        services.AddTransient<IConsultantServiceServices, ConsultantServiceServices>();
        services.AddTransient<IConsultantServices, ConsultantService>();
        services.AddTransient<ILeadRepository, LeadRepository>();
        services.AddTransient<ILeadService, LeadService>();
        // O pedido de exclusão de conta do consultor (docs/specs/exclusao-de-conta-consultor.md, EC1): só o pedido, a carência e o que impede. A EXECUÇÃO (os apagadores) é a EC2 e a EC3.
        services.AddTransient<core.domain.Interfaces.Infrastructure.IConsultantDeletionRepository, core.infrastructure.Repositories.Erasure.ConsultantDeletionRepository>();
        services.AddTransient<core.domain.Interfaces.Services.IConsultantDeletionService, core.domain.Services.Deletion.ConsultantDeletionService>();
        // A EXECUÇÃO da exclusão (EC2): apaga os dados do consultor e, por último, conclui (anonimiza o perfil). Reconfere tudo aqui; quem chama (o consultant-bff, EC3) só orquestra.
        services.AddTransient<core.domain.Interfaces.Infrastructure.IConsultantErasureRepository, core.infrastructure.Repositories.Erasure.ConsultantErasureRepository>();
        services.AddTransient<core.domain.Interfaces.Services.IConsultantErasureService, core.domain.Services.Deletion.ConsultantErasureService>();
        // O vídeo de boas-vindas do consultor (docs/specs/video-boas-vindas-consultor.md): as tentativas, o consumidor dos resultados do core-media e a manutenção. Tudo desligado por padrão
        // (WelcomeVideo:Enabled): nada cria fila no RabbitMQ até alguém ligar de propósito, depois de o core-media existir. Os limites vêm da seção WelcomeVideo:Parameters (padrões da spec).
        services.AddSingleton(configuration.GetSection("WelcomeVideo:Parameters").Get<core.domain.Services.WelcomeVideo.WelcomeVideoConfiguration>() ?? new core.domain.Services.WelcomeVideo.WelcomeVideoConfiguration());
        services.AddTransient<core.domain.Interfaces.Infrastructure.IWelcomeVideoRepository, core.infrastructure.Repositories.Platform.WelcomeVideoRepository>();
        services.AddTransient<core.domain.Interfaces.EventPublishers.IWelcomeVideoEventPublisher, core.infrastructure.Publishers.WelcomeVideoEventPublisher>();
        services.AddTransient<core.domain.Interfaces.Services.IWelcomeVideoService, core.domain.Services.WelcomeVideo.WelcomeVideoService>();
        services.AddTransient<core.domain.Interfaces.Services.IConsultantVideoEraser>(sp => sp.GetRequiredService<core.domain.Interfaces.Services.IWelcomeVideoService>());
        services.AddHostedService<core.IoC.Messaging.WelcomeVideoEventsConsumer>();
        // A vitrine pública do consultor (docs/specs/divulgacao-linkedin-consultor.md, 6.5): liga, desliga e endereço. A página pública é renderizada fora do core.
        services.AddTransient<core.domain.Interfaces.Infrastructure.IShowcaseRepository, core.infrastructure.Repositories.Showcase.ShowcaseRepository>();
        services.AddTransient<core.domain.Interfaces.Services.IShowcaseService, core.domain.Services.Showcase.ShowcaseService>();
        services.AddTransient<core.domain.Interfaces.Infrastructure.IShowcasePageRepository, core.infrastructure.Repositories.Showcase.ShowcasePageRepository>();
        services.AddTransient<core.domain.Services.Showcase.IShowcasePageService, core.domain.Services.Showcase.ShowcasePageService>();
        // A entrega das páginas: o core renderiza e avisa o core-media (RabbitMQ) para gravar no bucket ou apagar. DESLIGADA por padrão (Showcase:Publisher:Enabled).
        services.AddSingleton(core.IoC.ShowcasePublishing.DeliveryFrom(hostConfiguration));
        services.AddTransient<core.domain.Interfaces.EventPublishers.IShowcaseEventPublisher, core.infrastructure.Publishers.ShowcaseEventPublisher>();
        services.AddTransient<core.domain.Services.Showcase.IShowcasePublisher, core.domain.Services.Showcase.ShowcasePublisher>();
        // A vitrine na exclusão de conta do consultor (EC7): retira a página e apaga o registro (endereço e consentimento) ao executar a exclusão.
        services.AddTransient<core.domain.Interfaces.Infrastructure.IShowcaseErasureRepository, core.infrastructure.Repositories.Erasure.ShowcaseErasureRepository>();
        services.AddTransient<core.domain.Interfaces.Services.IConsultantShowcaseEraser, core.domain.Services.Showcase.ShowcaseEraser>();
        services.AddHostedService<core.IoC.ShowcaseReconcileJob>();
        services.AddHostedService<core.IoC.Messaging.WelcomeVideoMaintenanceJob>();

        return services;
    }
}
