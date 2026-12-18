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
using Npgsql;
using Serilog;
using Serilog.Events;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using coreServices = core.Services;
using core.IoC.Modules;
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

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, loggerConfiguration) => loggerConfiguration
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore.Hosting", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.AspNetCore.Mvc", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.AspNetCore.Routing", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .WriteTo.Elasticsearch(new[] { new Uri(context.Configuration["Elasticsearch:Uri"] ?? "http://localhost:9200") }, opts =>
            {
                opts.DataStream = new DataStreamName("logs", "core", context.HostingEnvironment.EnvironmentName.ToLowerInvariant());
                // Failure derrubava o processo inteiro (SIGABRT) se o Elasticsearch não estivesse
                // acessível no boot — visto de verdade no core-vocacional em produção. Silent deixa
                // o app subir normalmente e só perde log se o ES estiver fora.
                opts.BootstrapMethod = BootstrapMethod.Silent;
            }));

// Add services to the container.
builder.Services.AddGrpc(options => options.Interceptors.Add<LoggingInterceptor>());

var environmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

var configuration = new ConfigurationBuilder()
    .AddJsonFile($"appsettings.json", true, true)
    .AddJsonFile($"appsettings.{environmentName}.json", true, true)
    .AddEnvironmentVariables().Build();

// Cada módulo registra o que é seu (core/IoC/Modules). A ORDEM importa só para os serviços de segundo plano, que sobem na ordem do registro:
// Platform (SettingsRefreshJob primeiro) -> Relationship -> Consultant -> Messaging (MassTransit e o consumidor da jornada).
builder.Services.AddPlatformModule(configuration, environmentName);
builder.Services.AddTalentModule(configuration);
builder.Services.AddRelationshipModule(configuration);
builder.Services.AddConsultantModule(configuration, builder.Configuration);
builder.Services.AddMessagingModule(configuration);

var app = builder.Build();
core.Services.GrpcSupport.UseLogger(app.Services.GetRequiredService<ILoggerFactory>());

// Configure the HTTP request pipeline.
app.MapGrpcService<coreServices.AuthenticationService>();
app.MapGrpcService<coreServices.NotificationService>();
app.MapGrpcService<coreServices.ConsultantService>();
app.MapGrpcService<coreServices.TalentService>();
app.MapGrpcService<coreServices.AccountService>();
app.MapGrpcService<coreServices.ConsultantServicesService>();
app.MapGrpcService<coreServices.ProfileService>();
app.MapGrpcService<coreServices.TutorialService>();
app.MapGrpcService<coreServices.JourneyService>();
app.MapGrpcService<coreServices.ReviewsService>();
app.MapGrpcService<coreServices.MatchingService>();
app.MapGrpcService<coreServices.LeadsService>();
app.MapGrpcService<coreServices.ConversationsService>();
app.MapGrpcService<coreServices.WelcomeVideoGrpc>();
app.MapGrpcService<coreServices.ShowcaseGrpc>();
app.MapGrpcService<coreServices.ModerationGrpcService>();
app.MapGrpcService<coreServices.SessionsGrpcService>();
app.MapGrpcService<coreServices.SessionNotesGrpcService>();
app.MapGrpcService<coreServices.SessionOpsGrpcService>();
app.MapGrpcService<coreServices.SettingsGrpcService>();
app.MapGrpcService<coreServices.PonteMetricsGrpcService>();
app.MapGrpcService<coreServices.ConsultantDeletionGrpcService>();

app.MapGet("/", () => "Communication with gRPC endpoints must be made through a gRPC client. To learn how to create a client, visit: https://go.microsoft.com/fwlink/?linkid=2086909");


app.Run();
