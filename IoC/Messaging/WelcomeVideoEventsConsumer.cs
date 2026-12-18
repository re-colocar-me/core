using System.Text;
using core.domain.Interfaces.Infrastructure;
using core.domain.Services;
using core.domain.Services.WelcomeVideo;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using core.domain.Services.Journey;

namespace core.IoC.Messaging
{
    /// <summary>Configuração (seção <c>WelcomeVideo</c>) do vídeo de boas-vindas no <c>core</c>: o consumidor dos resultados do <c>core-media</c> e a rotina de manutenção.</summary>
    public class WelcomeVideoOptions
    {
        public const string Section = "WelcomeVideo";

        /// <summary>
        /// Liga o consumidor e a rotina. <b>Desligado por padrão</b>: publicar o código não cria fila nem mexe no RabbitMQ até alguém ligar de propósito, depois de o <c>core-media</c> existir.
        /// Valor que não é <c>true</c> ou <c>false</c> conta como desligado.
        /// </summary>
        public bool Enabled { get; set; }

        /// <remarks>Sem valor padrão de propósito: o binder do .NET SOMA um array configurado ao inicializador da propriedade.</remarks>
        public int[]? RetryDelaysSeconds { get; set; }

        public ushort Prefetch { get; set; } = 10;
    }

    /// <summary>
    /// Consome o que o <c>core-media</c> publica sobre o vídeo (docs/specs/video-boas-vindas-consultor.md, seções 7.1 e 12.3): o arquivo chegou (<c>consultant.video.uploaded</c>), o resultado
    /// da conversão (<c>consultant.video.processed</c>) e a confirmação de que os objetos foram apagados (<c>consultant.video.erased</c>). No padrão do <see cref="JourneyEventsConsumer"/>:
    /// a mensagem só é confirmada depois de aplicada, ou depois de entregue com segurança à fila de retry ou à de mortos.
    /// </summary>
    /// <remarks>
    /// Topologia (declarada na subida, idempotente): o exchange de tópicos <c>consultant-video</c>; a fila durável <c>core.consultant-video</c> ligada às três chaves; uma fila
    /// <c>core.consultant-video.retry.{N}s</c> por atraso (TTL de N segundos; ao expirar volta à principal pelo exchange padrão) e <c>core.consultant-video.dead</c>. Como a volta pelo exchange
    /// padrão troca a chave de roteamento, o tipo do evento viaja no cabeçalho <c>x-event</c> das cópias.
    /// </remarks>
    public class WelcomeVideoEventsConsumer : BackgroundService
    {
        public const string Queue = "core.consultant-video";
        public const string DeadQueue = "core.consultant-video.dead";
        public const string AttemptHeader = "x-attempt";
        public const string ErrorHeader = "x-error";
        public const string EventHeader = "x-event";

        private static readonly string[] BoundEvents = [WelcomeVideoEvents.Uploaded, WelcomeVideoEvents.Processed, WelcomeVideoEvents.Erased];
        private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(10);

        public static string RetryQueue(int delaySeconds) => $"{Queue}.retry.{delaySeconds}s";

        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _configuration;
        private readonly WelcomeVideoOptions _options;
        private readonly JourneyRetryPolicy _policy;
        private readonly ILogger<WelcomeVideoEventsConsumer> _logger;

        public WelcomeVideoEventsConsumer(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<WelcomeVideoEventsConsumer> logger)
        {
            _scopes = scopes;
            _configuration = configuration;
            _logger = logger;
            _options = configuration.GetSection(WelcomeVideoOptions.Section).Get<WelcomeVideoOptions>() ?? new WelcomeVideoOptions();
            _policy = new JourneyRetryPolicy(_options.RetryDelaysSeconds is { Length: > 0 } configured ? configured : null);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("Consumidor do vídeo de boas-vindas desligado ({Section}:Enabled=false).", WelcomeVideoOptions.Section);
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunConnectionAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Consumidor da fila {Queue} perdeu a conexão com o RabbitMQ; nova tentativa em {Seconds}s.", Queue, ReconnectDelay.TotalSeconds);
                }

                try { await Task.Delay(ReconnectDelay, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task RunConnectionAsync(CancellationToken stop)
        {
            var factory = new ConnectionFactory
            {
                HostName = _configuration["RabbitMQ:Host"],
                UserName = _configuration["RabbitMQ:UserName"],
                Password = _configuration["RabbitMQ:Password"],
                DispatchConsumersAsync = true,
                AutomaticRecoveryEnabled = false
            };

            using var connection = factory.CreateConnection("core-welcome-video-events");
            using var channel = connection.CreateModel();

            var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.ConnectionShutdown += (_, args) => lost.TrySetResult();

            DeclareTopology(channel);
            channel.ConfirmSelect();
            channel.BasicQos(0, _options.Prefetch, global: false);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.Received += async (_, delivery) =>
            {
                try
                {
                    await HandleAsync(channel, delivery, stop);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Falha ao tratar a mensagem {DeliveryTag} de {Queue}; devolvida à fila.", delivery.DeliveryTag, Queue);
                    try { channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true); } catch { /* canal já caiu: o broker reentrega */ }
                }
            };
            channel.BasicConsume(Queue, autoAck: false, consumerTag: "core-welcome-video-events", consumer);
            _logger.LogInformation("Consumindo a fila {Queue} (atrasos de retry: {Delays}s).", Queue, string.Join(",", _policy.DelaysSeconds));

            using var stopped = stop.Register(() => lost.TrySetResult());
            await lost.Task;
            stop.ThrowIfCancellationRequested();
            throw new IOException("Conexão com o RabbitMQ encerrada.");
        }

        private void DeclareTopology(IModel channel)
        {
            channel.ExchangeDeclare(WelcomeVideoEvents.Exchange, ExchangeType.Topic, durable: true);
            channel.QueueDeclare(Queue, durable: true, exclusive: false, autoDelete: false);
            foreach (var key in BoundEvents)
                channel.QueueBind(Queue, WelcomeVideoEvents.Exchange, key);
            channel.QueueDeclare(DeadQueue, durable: true, exclusive: false, autoDelete: false);
            foreach (var seconds in _policy.DelaysSeconds.Distinct())
            {
                channel.QueueDeclare(RetryQueue(seconds), durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
                {
                    ["x-message-ttl"] = seconds * 1000,
                    ["x-dead-letter-exchange"] = string.Empty,
                    ["x-dead-letter-routing-key"] = Queue
                });
            }
        }

        private async Task HandleAsync(IModel channel, BasicDeliverEventArgs delivery, CancellationToken stop)
        {
            var attempt = ReadAttempt(delivery.BasicProperties);
            var eventKey = ReadEvent(delivery);

            VideoProcessResult result;
            await using (var scope = _scopes.CreateAsyncScope())
            {
                var processor = new WelcomeVideoEventProcessor(scope.ServiceProvider.GetRequiredService<IWelcomeVideoRepository>(), scope.ServiceProvider.GetRequiredService<TimeProvider>());
                result = await processor.ProcessAsync(eventKey, delivery.Body, stop);
            }

            switch (result.Outcome)
            {
                case VideoProcessing.Done:
                    channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    return;

                case VideoProcessing.Retry when _policy.DelayAfterFailure(attempt) is { } delay:
                    _logger.LogWarning("Evento do vídeo {Event} adiado em {Delay}s (tentativa {Attempt} de {Max}): {Reason}", eventKey, delay, attempt, _policy.MaxAttempts, result.Reason);
                    Republish(channel, RetryQueue(delay), delivery, eventKey, attempt + 1, result.Reason);
                    channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    return;

                default:
                    // Mensagem inválida, ou as tentativas acabaram. O texto fixo é o que o alerta procura.
                    _logger.LogError("consultant-video: mensagem {Event} enviada para {DeadQueue} depois de {Attempt} tentativa(s): {Reason}. Corpo: {Body}",
                        eventKey, DeadQueue, attempt, result.Reason, Encoding.UTF8.GetString(delivery.Body.Span));
                    Republish(channel, DeadQueue, delivery, eventKey, attempt, result.Reason);
                    channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    return;
            }
        }

        private static void Republish(IModel channel, string queue, BasicDeliverEventArgs original, string eventKey, int attempt, string? reason)
        {
            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = original.BasicProperties?.ContentType ?? "application/json";
            properties.Headers = new Dictionary<string, object>
            {
                [AttemptHeader] = attempt,
                [EventHeader] = eventKey,
                [ErrorHeader] = Truncate(reason ?? string.Empty, 500)
            };

            channel.BasicPublish(exchange: string.Empty, routingKey: queue, mandatory: false, basicProperties: properties, body: original.Body);
            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(10));
        }

        /// <summary>O tipo do evento: o cabeçalho das cópias, ou a chave de roteamento da entrega original.</summary>
        internal static string ReadEvent(BasicDeliverEventArgs delivery)
        {
            if (delivery.BasicProperties?.Headers is { } headers && headers.TryGetValue(EventHeader, out var value))
            {
                var text = value switch { byte[] bytes => Encoding.UTF8.GetString(bytes), string s => s, _ => null };
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            return delivery.RoutingKey;
        }

        private static int ReadAttempt(IBasicProperties? properties)
        {
            if (properties?.Headers is { } headers && headers.TryGetValue(AttemptHeader, out var value))
            {
                var attempt = value switch
                {
                    int i => i,
                    long l => (int)l,
                    byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
                    _ => 1
                };
                return Math.Max(1, attempt);
            }
            return 1;
        }

        private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
    }

    /// <summary>
    /// A rotina de manutenção do vídeo: tentativa travada em <c>Uploaded</c> vira <c>Failed</c>, e pedido de exclusão sem confirmação do <c>core-media</c> é reenviado. Liga e desliga com
    /// <c>WelcomeVideo:Enabled</c>, junto do consumidor. Uma falha não derruba o host.
    /// </summary>
    public class WelcomeVideoMaintenanceJob : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _configuration;
        private readonly ILogger<WelcomeVideoMaintenanceJob> _logger;

        public WelcomeVideoMaintenanceJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<WelcomeVideoMaintenanceJob> logger)
        {
            _scopes = scopes;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken);
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Uma rodada. Lê a chave a cada vez. Devolve nulo se desligada ou se falhou.</summary>
        public async Task<(int Failed, int Republished)?> TickAsync(CancellationToken ct)
        {
            if (!(bool.TryParse(_configuration[$"{WelcomeVideoOptions.Section}:Enabled"], out var enabled) && enabled))
                return null;
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var run = await scope.ServiceProvider.GetRequiredService<core.domain.Interfaces.Services.IWelcomeVideoService>().MaintainAsync(ct);
                if (run.Failed > 0 || run.Republished > 0)
                    _logger.LogInformation("Vídeo de boas-vindas: {Failed} tentativa(s) travada(s) marcada(s) como falha e {Republished} pedido(s) de exclusão reenviado(s).", run.Failed, run.Republished);
                return run;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A manutenção do vídeo de boas-vindas falhou; a próxima rodada tenta de novo.");
                return null;
            }
        }
    }
}
