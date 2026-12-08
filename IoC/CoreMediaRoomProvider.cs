using core.domain.Interfaces.Infrastructure;
using core.domain.Services.Sessions;
using core_media.Grpc;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Options;

namespace core.IoC
{
    /// <summary>As salas de vídeo no <c>core-media</c> (gRPC interno). Qualquer falha de rede ou do serviço vira <see cref="SessionRoomUnavailableException"/>; o ticket nunca vai a log.</summary>
    public sealed class CoreMediaRoomProvider(IOptions<SessionHostOptions> options) : ISessionRoomProvider
    {
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

        public async Task<SessionRoomTicket> JoinAsync(Guid sessionId, string? currentMeetingId, SessionActor actor, CancellationToken ct = default)
        {
            var request = new JoinRoomRequest { SessionId = sessionId.ToString(), MeetingId = currentMeetingId ?? string.Empty, Role = actor == SessionActor.Consultant ? "consultant" : "talent" };
            var reply = await CallAsync((client, call) => client.JoinRoomAsync(request, call), ct);
            return new SessionRoomTicket(reply.MeetingId, reply.MeetingJson, reply.AttendeeJson);
        }

        public async Task DeleteAsync(string meetingId, CancellationToken ct = default)
            => await CallAsync((client, call) => client.DeleteRoomAsync(new DeleteRoomRequest { MeetingId = meetingId }, call), ct);

        private async Task<T> CallAsync<T>(Func<Rooms.RoomsClient, CallOptions, AsyncUnaryCall<T>> call, CancellationToken ct)
        {
            try
            {
                using var channel = GrpcChannel.ForAddress(options.Value.MediaAddress);
                return await call(new Rooms.RoomsClient(channel), new CallOptions(deadline: DateTime.UtcNow.Add(Deadline), cancellationToken: ct));
            }
            catch (Exception ex) when (ex is RpcException or HttpRequestException or UriFormatException or ArgumentException && !ct.IsCancellationRequested)
            {
                throw new SessionRoomUnavailableException("O serviço de vídeo está indisponível.", ex);
            }
        }
    }
}
