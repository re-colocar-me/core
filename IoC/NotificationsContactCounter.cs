using core.domain.Interfaces.Infrastructure;
using core_notifications.Grpc;
using Grpc.Net.Client;

namespace core.IoC
{
    /// <summary>
    /// Pergunta ao <c>core-notifications</c> (gRPC interno) quantos dos perfis têm e-mail verificado: só números voltam, nunca quem. A lista de ids vai na chamada e não é guardada nem escrita no log.
    /// Falha de rede ou do serviço sobe como exceção: quem chama (a medição) trata como "não medido".
    /// </summary>
    public sealed class NotificationsContactCounter(IConfiguration configuration) : IVerifiedContactCounter
    {
        public const string AddressKey = "Notifications:Address";
        public const string DefaultAddress = "http://core-notifications:8081";
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

        public async Task<VerifiedContactCounts> CountAsync(IReadOnlyCollection<Guid> profileIds, CancellationToken ct = default)
        {
            var request = new CountVerifiedRequest();
            request.ProfileIds.AddRange(profileIds.Select(id => id.ToString()));
            using var channel = GrpcChannel.ForAddress(configuration[AddressKey] ?? DefaultAddress);
            var reply = await new ContactStats.ContactStatsClient(channel).CountVerifiedAsync(request, deadline: DateTime.UtcNow.Add(Deadline), cancellationToken: ct);
            return new VerifiedContactCounts(reply.Asked, reply.EmailVerified);
        }
    }
}
