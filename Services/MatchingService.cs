using core.domain;
using core.domain.Interfaces.Services;
using Grpc.Core;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>Match talento-consultor (docs/specs/match-talento-consultor.md). Traduz o resultado do <c>MatchService</c>; a pontuação não sai daqui.</summary>
    public class MatchingService : Match.MatchBase
    {
        private readonly IMatchService _match;
        private readonly IProfileService _profiles;
        private readonly IConversationService _conversations;

        private readonly IWelcomeVideoService? _welcomeVideos;

        public MatchingService(IMatchService match, IProfileService profiles, IConversationService conversations, IWelcomeVideoService? welcomeVideos = null)
        {
            _welcomeVideos = welcomeVideos;
            _match = match;
            _profiles = profiles;
            _conversations = conversations;
        }

        public override async Task<defaultReply> ListConsultantsForTalent(ListForTalentRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                if (!Guid.TryParse(request.CandidateId, out var candidateId) || candidateId == Guid.Empty)
                    throw new ArgumentException("candidateId inválido.");

                var listing = await _match.ListForTalentAsync(candidateId, request.HasServiceName ? request.ServiceName : null, request.UseAffinity);
                var profiles = (await _profiles.GetByIdsAsync(listing.Items.Select(x => x.Consultant.ProfileId))).ToDictionary(x => x.Id);

                // O selo "1ª conversa grátis" não entra na pontuação (a ordem do match não muda); só enfeita o cartão.
                var firstConversationBadges = await _conversations.GetFirstConversationBadgesAsync(listing.Items.Select(x => x.Consultant.Id));

                // O vídeo de boas-vindas aprovado é um enfeite do cartão: se a leitura falhar, a lista segue sem vídeo (a ordem e o resto não mudam).
                var approvedVideos = new Dictionary<Guid, PublicWelcomeVideo>();
                if (_welcomeVideos is not null)
                {
                    try { approvedVideos = await _welcomeVideos.GetApprovedForTalentsAsync(listing.Items.Select(x => x.Consultant.Id).ToList()); }
                    catch (Exception) { /* segue sem vídeo */ }
                }

                var data = new ListForTalentReply { AffinityUsed = listing.AffinityUsed };
                foreach (var item in listing.Items)
                {
                    var consultant = item.Consultant;
                    var message = new MatchedConsultantItem
                    {
                        Id = consultant.Id.ToString(), Name = consultant.Name.FullName, RatingAverage = item.RatingAverage, RatingCount = item.RatingCount,
                        Position = item.Position, BestMatch = item.BestMatch, NewHere = item.NewHere
                    };
                    if (firstConversationBadges.TryGetValue(consultant.Id, out var firstConversationMinutes))
                        message.FirstConversationMinutes = firstConversationMinutes;
                    if (approvedVideos.TryGetValue(consultant.Id, out var video))
                        message.WelcomeVideo = new MatchWelcomeVideo { VideoKey = video.VideoKey, PosterKey = video.PosterKey, DurationSeconds = (double)video.DurationSeconds, Transcript = video.Transcript ?? string.Empty };
                    message.Services.AddRange(item.Services);
                    message.Skills.AddRange(consultant.Skills.Select(x => x.Name));
                    if (profiles.TryGetValue(consultant.ProfileId, out var profile))
                    {
                        message.PictureUrl = profile.PictureUrl ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(profile.BioText)) message.Bio = profile.BioText;
                    }
                    if (item.NextSlot is { } slot) message.NextSlot = slot.ToString("yyyy-MM-ddTHH:mm:ss");
                    if (item.Reason is not null) message.Reason = item.Reason;
                    data.Consultants.Add(message);
                }

                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (ArgumentException ex)
            {
                reply.Statuscode = 400;
                reply.Error = new error { Code = 400, Message = ex.Message };
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = ex.Message };
            }
            return reply;
        }
    }
}
