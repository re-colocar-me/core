using core.Auditing;
using core.domain.Auditing;
using core.domain.Configurations;
using core.domain.Entities;
using core.domain.Interfaces.Infrastructure.Repositories;
using core.domain.Interfaces.Services;
using core.domain.Services.Conversations;
using core.domain.Services.Match;
using core.infrastructure;
using core.infrastructure.Auditing;
using core.infrastructure.ExternalServices.Linkedin;
using core.infrastructure.ExternalServices.Hermes;
using core.infrastructure.ExternalServices.Elasticsearch;
using core.infrastructure.Repositories;
using core.Middleware;
using Serilog;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using core.domain.Services.Account;
using core.domain.Services.Journey;
using core.domain.Services.Leads;
using core.domain.Services.Notifications;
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

/// <summary>Identidade (perfil), notificações, parâmetros da plataforma (com a atualização periódica), medição da ponte, auditoria e o banco (EF Core). Vai primeiro porque o SettingsRefreshJob precisa ser o primeiro serviço de segundo plano.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services, IConfiguration configuration, string? environmentName)
    {
        services.AddOptions();
        services.Configure<LinkedinConfigurations>(configuration.GetSection(LinkedinConfigurations.LinkedinOptions));
        services.Configure<FacebookConfigurations>(configuration.GetSection(FacebookConfigurations.FacebookOptions));
        services.Configure<JwtConfiguration>(configuration.GetSection(JwtConfiguration.JwtOptions));
        services.Configure<ScheduleServiceConfiguration>(configuration.GetSection(ScheduleServiceConfiguration.ScheduleServiceOptions));
        services.Configure<HermesAgentConfigurations>(configuration.GetSection(HermesAgentConfigurations.HermesAgentOptions));
        services.Configure<TutorialConfiguration>(configuration.GetSection(TutorialConfiguration.TutorialOptions));
        services.AddSingleton(TimeProvider.System);
        services.AddTransient<IProfileRepository, ProfileRepository>();
        services.AddTransient<INotificationRepository, NotificationRepository>();
        services.AddTransient<IProfileService, ProfileServices>();
        services.AddTransient<INotificationService, NotificationService>();
        // Os parâmetros da ponte são ajustáveis no backoffice (seção 39 de ponte-talento-consultor.md): UMA instância guarda a configuração em vigor (os padrões do código até a primeira leitura do banco), e
        // cada serviço, que é Transient, recebe a que está em vigor no momento em que é criado.
        services.AddSingleton<core.domain.Interfaces.Services.ConversationConfigurationHolder>();
        services.AddTransient(sp => sp.GetRequiredService<core.domain.Interfaces.Services.ConversationConfigurationHolder>().Current);
        services.AddTransient<core.domain.Interfaces.Infrastructure.ISettingsRepository, core.infrastructure.Repositories.Platform.SettingsRepository>();
        services.AddTransient<core.domain.Interfaces.Services.ISettingsService, core.domain.Services.Settings.SettingsService>();
        // A medição da ponte para a equipe (seção 40): só leitura, agregada e sem identidade.
        services.AddTransient<core.domain.Interfaces.Infrastructure.IPonteMetricsRepository, core.infrastructure.Repositories.Platform.PonteMetricsRepository>();
        services.AddTransient<core.domain.Interfaces.Services.IPonteMetricsService, core.domain.Services.Metrics.PonteMetricsService>();
        services.AddTransient<core.domain.Interfaces.Infrastructure.IInvitedTalentsReader, core.infrastructure.Repositories.Conversations.InvitedTalentsReader>();
        services.AddSingleton<core.domain.Interfaces.Infrastructure.IVerifiedContactCounter, core.IoC.NotificationsContactCounter>();
        // Registrado ANTES dos outros serviços de segundo plano: a primeira leitura roda no StartAsync, antes de eles começarem.
        services.AddHostedService<core.IoC.SettingsRefreshJob>();
        // Activity log (audit) — separate from the app's own Serilog pipeline/data stream on
        // purpose: business audit trail, not application logs. See docs/specs/activity-log-backoffice.md.
        var auditSerilogLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Elasticsearch(new[] { new Uri(configuration["Elasticsearch:Uri"] ?? "http://localhost:9200") }, opts =>
            {
                opts.DataStream = new DataStreamName("audit", "core", environmentName?.ToLowerInvariant() ?? "development");
                opts.BootstrapMethod = BootstrapMethod.Silent;
            })
            .CreateLogger();

        services.AddSingleton(new AuditLogger(auditSerilogLogger));
        services.AddScoped<ICurrentActorAccessor, CurrentActorAccessor>();
        services.AddScoped<IAuditSink, SerilogAuditSink>();
        services.AddSingleton(new Dictionary<Type, string>
        {
            [typeof(ServiceCategory)] = "Categorias e Serviços",
            [typeof(ConsultantServiceItem)] = "Categorias e Serviços"
        });
        services.AddScoped<AuditSaveChangesInterceptor>();

        // EnableRetryOnFailure abaixo só controla o intervalo ENTRE tentativas — cada tentativa
        // individual de abrir a conexão ainda respeita o "Timeout" da própria connection string, um
        // valor que mora no segredo do Kubernetes (fora do git, fora de code review). Uma rotação de
        // credenciais pode recriar esse segredo sem esse parâmetro, derrubando a política de retry
        // inteira sem nenhuma mudança de código — já aconteceu uma vez. Forçado aqui via
        // NpgsqlConnectionStringBuilder pra não depender de ninguém preservar isso manualmente no segredo.
        var connectionStringBuilder = new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("Default") ?? string.Empty);
        connectionStringBuilder.Timeout = Math.Max(30, connectionStringBuilder.Timeout);

        services.AddDbContext<ReColocarmeContext>((IServiceProvider serviceProvider, DbContextOptionsBuilder options) =>
        {
            options.UseNpgsql(connectionString: connectionStringBuilder.ConnectionString, dboptions =>
            {
                // Resiliência a restart de pod/blip de rede no Postgres em cluster (não mais o
                // auto-pause do Azure SQL free-tier, que motivou o valor original de 30s).
                dboptions.EnableRetryOnFailure(10, TimeSpan.FromSeconds(30), null);
                dboptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                dboptions.MigrationsAssembly(typeof(ReColocarmeContext).Assembly.GetName().Name);
            });
            options.AddInterceptors(serviceProvider.GetRequiredService<AuditSaveChangesInterceptor>());
        });

        return services;
    }
}
