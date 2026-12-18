using core.domain;
using core.domain.Entities;
using core.domain.Enums;
using core.domain.Interfaces.Infrastructure;
using core.domain.Interfaces.Services;
using core.domain.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using core.domain.Services.Profiles;

namespace core.Services
{
    public partial class TalentService
    {


        public override async Task<defaultReply> GetMyConnections(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                // Candidatos podem ter se conectado mais de uma vez com o mesmo consultor (histórico
                // real de dados de teste) - a lista de conexões é conceitualmente 1 por consultor,
                // então mantém só a mais recente de cada.
                var connections = (await _services.GetConnectionsForCandidate(Guid.Parse(request.OwnerId)))
                    .GroupBy(x => x.ConsultantId)
                    .Select(g => g.OrderByDescending(x => x.ConnectedAt).First())
                    .OrderByDescending(x => x.ConnectedAt)
                    .ToList();
                var consultantIds = connections.Select(x => x.ConsultantId).Distinct().ToList();
                var consultants = new Dictionary<Guid, core.domain.Entities.Consultant>();
                foreach (var consultantId in consultantIds)
                {
                    var consultant = await _services.GetConsultantById(consultantId);
                    if (consultant is not null)
                        consultants[consultantId] = consultant;
                }

                var profiles = (await _profileService.GetByIdsAsync(consultants.Values.Select(x => x.ProfileId)))
                    .ToDictionary(x => x.Id);

                var data = new GetMyConnectionsReply();
                data.Connections.AddRange(connections
                    .Where(x => consultants.ContainsKey(x.ConsultantId))
                    .Select(x =>
                    {
                        var consultant = consultants[x.ConsultantId];
                        var newItem = new connectionSummary()
                        {
                            Id = x.Id.ToString(),
                            ConsultantId = x.ConsultantId.ToString(),
                            ConsultantName = consultant.Name.FullName,
                            ConnectedAt = x.ConnectedAt.ToString("O"),
                            ShareSwotAnalysis = x.ShareSwotAnalysis
                        };
                        if (profiles.TryGetValue(consultant.ProfileId, out var profile))
                            newItem.PictureUrl = profile.PictureUrl;
                        return newItem;
                    }));

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> GetConsultantDetails(ConsultantIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var consultant = await _services.GetConsultantById(Guid.Parse(request.ConsultantId))
                    ?? throw new ArgumentException("Consultor não encontrado.");

                var profiles = await _profileService.GetByIdsAsync([consultant.ProfileId]);
                var profile = profiles.FirstOrDefault();

                var providedServices = await _services.GetProvidedServices(consultant.ProfileId);
                var weeklyAvailability = await _scheduleService.GetAvailabiltyListByOwner(consultant.ProfileId);
                var sporadicAvailability = await _scheduleService.GetBookableSporadicAvailabilityByOwner(consultant.ProfileId);

                var data = new GetConsultantDetailsReply()
                {
                    Id = consultant.Id.ToString(),
                    Name = consultant.Name.FullName,
                    PictureUrl = profile?.PictureUrl ?? string.Empty
                };
                if (!string.IsNullOrWhiteSpace(profile?.BioText))
                    data.Bio = profile!.BioText;

                data.Skills.AddRange(consultant.Skills.Select(x => x.Name));
                if ((await ApprovedVideosAsync([consultant.Id])).TryGetValue(consultant.Id, out var approvedVideo))
                    data.WelcomeVideo = ToProto(approvedVideo);

                data.ProvidedServices.AddRange(providedServices.Select(x => new service()
                {
                    Id = x.ServiceItem!.Id.ToString(),
                    Categoryname = x.ServiceItem.Category?.Name ?? string.Empty,
                    Name = x.ServiceItem.Name,
                    Description = x.ServiceItem.Description ?? string.Empty,
                    Offeringid = x.Id.ToString(),
                    Priceinlemoncoins = x.PriceInLemonCoins,
                    Format = x.Format.ToString(),
                    Sessioncount = x.SessionCount ?? 0,
                    IsSystem = x.ServiceItem.IsSystem
                }));

                foreach (var grouped in weeklyAvailability.GroupBy(x => x.WeekDay))
                {
                    var newAvailability = new availability() { Weekday = grouped.Key };
                    newAvailability.Items.AddRange(grouped.Select(x =>
                    {
                        var newItem = new availabilityitem()
                        {
                            Id = x.Id.ToString(),
                            Endtime = x.EndTime.ToString(),
                            Starttime = x.StartTime.ToString(),
                            Serviceid = x.ServiceId.ToString(),
                            Servicename = x.Service?.Name ?? string.Empty
                        };
                        if (x.PriceOverrideInLemonCoins.HasValue)
                            newItem.Priceoverrideinlemoncoins = x.PriceOverrideInLemonCoins.Value;
                        return newItem;
                    }));
                    data.WeeklyAvailability.Add(newAvailability);
                }

                data.SporadicAvailability.AddRange(sporadicAvailability.Select(x =>
                {
                    var newItem = new sporadicavailabilityitem()
                    {
                        Id = x.Id.ToString(),
                        Date = x.Date.ToString("yyyy-MM-dd"),
                        Starttime = x.StartTime.ToString(),
                        Endtime = x.EndTime.ToString(),
                        Reason = x.Reason ?? string.Empty,
                        Serviceid = x.ServiceId.ToString(),
                        Servicename = x.Service?.Name ?? string.Empty
                    };
                    if (x.PriceOverrideInLemonCoins.HasValue)
                        newItem.Priceoverrideinlemoncoins = x.PriceOverrideInLemonCoins.Value;
                    return newItem;
                }));

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> RemoveConnection(RemoveConnectionRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _services.RemoveConnection(Guid.Parse(request.CandidateId), Guid.Parse(request.ConsultantId));
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = e.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> ListConsultants(FilterRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var response = await _services.Filter(request.Name, request.Services!);
                var profiles = (await _profileService.GetByIdsAsync(response.Select(x => x.ProfileId)))
                    .ToDictionary(x => x.Id);
                var data = new ListConsultantsReply();
                var ratings = await _reviewService.GetPublicRatingsAsync(response.Select(x => x.Id));
                var firstConversationBadges = await _conversationService.GetFirstConversationBadgesAsync(response.Select(x => x.Id));
                var approvedVideos = await ApprovedVideosAsync(response.Select(x => x.Id).ToList());

                foreach (var item in response)
                {
                    var newConsultant = new consultant();
                    if (approvedVideos.TryGetValue(item.Id, out var approvedVideo))
                        newConsultant.WelcomeVideo = ToProto(approvedVideo);
                    if (firstConversationBadges.TryGetValue(item.Id, out var firstConversationMinutes))
                        newConsultant.FirstConversationMinutes = firstConversationMinutes;
                    if (ratings.TryGetValue(item.Id, out var rating))
                    {
                        newConsultant.RatingAverage = rating.Average;
                        newConsultant.RatingCount = rating.Count;
                    }
                    newConsultant.Id = item.Id.ToString();
                    newConsultant.Name = item.Name.FullName;

                    if (profiles.TryGetValue(item.ProfileId, out var profile))
                    {
                        newConsultant.PictureUrl = profile.PictureUrl;
                        if (!string.IsNullOrWhiteSpace(profile.BioText))
                            newConsultant.Bio = profile.BioText;
                    }

                    foreach (var grouped in item.Availabilities.GroupBy(x => x.WeekDay))
                    {
                        var newAvailability = new availability();
                        newAvailability.Items.AddRange(grouped.Select(x => new availabilityitem()
                        {
                            Id = x.Id.ToString(),
                            Endtime = x.EndTime.ToString(),
                            Starttime = x.StartTime.ToString()
                        }));
                        newConsultant.Availabilities.Add(newAvailability);

                    }

                    // Um consultor pode ter várias ofertas (preço/formato/sessões diferentes) do mesmo
                    // ConsultantServiceItem — aqui só listamos o nome do serviço uma vez, não uma vez por oferta.
                    newConsultant.Services.AddRange(item.ProvidedServices
                        .Where(x => x.ServiceItem != null)
                        .GroupBy(x => x.ServiceItemId)
                        .Select(g => g.First().ServiceItem!.Name));
                    newConsultant.Skills.AddRange(item.Skills.Select(x => x.Name));
                    data.Consultants.Add(newConsultant);
                }

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = ex.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> SearchProfiles(SearchProfilesRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                RoleType? role = System.Enum.TryParse<RoleType>(request.Role, out var parsedRole) ? parsedRole : null;
                var profiles = await _profileService.SearchProfilesAsync(request.Name, role);

                var data = new SearchProfilesReply();
                data.Items.AddRange(profiles.Select(p => new profileSearchResult
                {
                    Id = p.Id.ToString(),
                    Name = p.Name.FullName,
                    Role = p.Role.ToString()
                }));

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = ex.Message
                };
            }
            return reply;
        }

        // O nome abreviado de várias pessoas pelo id (core.domain, ProfileDisplayNames): é o que o backoffice mostra no extrato de Lemon Coins no lugar do id.
        public override async Task<defaultReply> GetProfileDisplayNames(GetProfileDisplayNamesRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var ids = ProfileDisplayNames.ParseIds(request.Ids);
                var names = ids.Count == 0 ? new Dictionary<Guid, string>() : ProfileDisplayNames.For(await _profileService.GetByIdsAsync(ids));

                var data = new GetProfileDisplayNamesReply();
                data.Items.AddRange(names.Select(x => new profileDisplayName { Id = x.Key.ToString(), DisplayName = x.Value }));

                reply.Statuscode = Constants.SuccessStatusCode;
                reply.Data = Any.Pack(data);
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = ex.Message };
            }
            return reply;
        }

        public override async Task<defaultReply> Connect(ConnectRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                await _services.Connect(
                    Guid.Parse(request.ConsultantId),
                    Guid.Parse(request.CandidateId),
                    request.CandidateFirstName,
                    request.CandidateLastName,
                    request.HasCandidateEmail ? request.CandidateEmail : null,
                    request.HasCandidatePictureUrl ? request.CandidatePictureUrl : null,
                    request.HasCandidateTelephoneCountryCode ? request.CandidateTelephoneCountryCode : null,
                    request.HasCandidateTelephoneAreaCode ? request.CandidateTelephoneAreaCode : null,
                    request.HasCandidateTelephoneNumber ? request.CandidateTelephoneNumber : null,
                    request.ShareSwotAnalysis);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = ex.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> SetConnectionSharing(SetConnectionSharingRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var changed = await _services.SetConnectionSharing(
                    Guid.Parse(request.CandidateId),
                    Guid.Parse(request.ConsultantId),
                    request.Share,
                    request.HasVocationalSummary ? request.VocationalSummary : null);
                reply.Data = Any.Pack(new SetConnectionSharingReply { Changed = changed });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception ex)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error() { Message = ex.Message };
            }
            return reply;
        }
    }
}
