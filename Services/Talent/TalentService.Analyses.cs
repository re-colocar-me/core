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


        public override async Task<defaultReply> GenerateSwotAnalysis(GenerateSwotAnalysisRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var ownerId = Guid.Parse(request.OwnerId);
                var analysisText = await _resumeSuggestionService.SuggestSwotAnalysisAsync(ownerId, request.VocationalSummary);
                await _swotAnalysisRepository.SaveAsync(ownerId, analysisText, request.VocationalSummary);
                await StartNeedsExtractionAsync(ownerId, analysisText);
                await _journeyRecorder.RecordAsync(ownerId, JourneyEventType.SwotGenerated);

                reply.Data = Any.Pack(new SwotAnalysisReply { Found = true, AnalysisText = analysisText, UpdatedAt = DateTime.UtcNow.ToString("O") });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // As necessidades do SWOT para o match (spec do match, 4.1): o texto para a pessoa não muda e gerar o SWOT nunca espera nem falha por causa disto.
        private async Task StartNeedsExtractionAsync(Guid ownerId, string analysisText)
        {
            try
            {
                _matchService.StartNeedsExtraction(ownerId, analysisText, await _matchService.ListCatalogSkillNamesAsync());
            }
            catch (Exception)
            {
                // Sem as necessidades o match usa os demais critérios.
            }
        }

        public override async Task<defaultReply> GetSwotAnalysis(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var record = await _swotAnalysisRepository.GetAsync(Guid.Parse(request.OwnerId));
                var swotReply = new SwotAnalysisReply { Found = record != null, AnalysisText = record?.AnalysisText ?? string.Empty };
                if (record?.UpdatedAt is not null)
                    swotReply.UpdatedAt = record.UpdatedAt.Value.ToString("O");

                reply.Data = Any.Pack(swotReply);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> GenerateSkillGapAnalysis(GenerateSkillGapAnalysisRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var ownerId = Guid.Parse(request.OwnerId);
                var analysisText = await _resumeSuggestionService.SuggestSkillGapAsync(ownerId, request.VocationalSummary);
                await _skillGapAnalysisRepository.SaveAsync(ownerId, analysisText);

                reply.Data = Any.Pack(new SkillGapAnalysisReply { Found = true, AnalysisText = analysisText, UpdatedAt = DateTime.UtcNow.ToString("O") });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> GetSkillGapAnalysis(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var record = await _skillGapAnalysisRepository.GetAsync(Guid.Parse(request.OwnerId));
                var skillGapReply = new SkillGapAnalysisReply { Found = record != null, AnalysisText = record?.AnalysisText ?? string.Empty };
                if (record?.UpdatedAt is not null)
                    skillGapReply.UpdatedAt = record.UpdatedAt.Value.ToString("O");

                reply.Data = Any.Pack(skillGapReply);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // docs/specs/sugestao-melhoria-perfil-linkedin-talent.md
        public override async Task<defaultReply> GenerateLinkedinSuggestion(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var ownerId = Guid.Parse(request.OwnerId);
                var suggestionText = await _resumeSuggestionService.SuggestLinkedinProfileAsync(ownerId);
                await _linkedinSuggestionRepository.SaveAsync(ownerId, suggestionText);
                await _journeyRecorder.RecordAsync(ownerId, JourneyEventType.LinkedinReviewGenerated);

                reply.Data = Any.Pack(new LinkedinSuggestionReply { Found = true, SuggestionText = suggestionText, UpdatedAt = DateTime.UtcNow.ToString("O") });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> GetLinkedinSuggestion(OwnerIdRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var record = await _linkedinSuggestionRepository.GetAsync(Guid.Parse(request.OwnerId));
                var linkedinReply = new LinkedinSuggestionReply { Found = record != null, SuggestionText = record?.SuggestionText ?? string.Empty };
                if (record?.UpdatedAt is not null)
                    linkedinReply.UpdatedAt = record.UpdatedAt.Value.ToString("O");

                reply.Data = Any.Pack(linkedinReply);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // docs/specs/carta-apresentacao-sob-demanda-talent.md
        public override async Task<defaultReply> SuggestCoverLetter(SuggestCoverLetterRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var coverLetterText = await _resumeSuggestionService.SuggestCoverLetterAsync(Guid.Parse(request.OwnerId), request.JobDescription);

                reply.Data = Any.Pack(new SuggestCoverLetterReply { CoverLetterText = coverLetterText });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // docs/specs/simulacao-entrevista-ia-talent.md
        public override async Task<defaultReply> SuggestInterviewQuestions(SuggestInterviewQuestionsRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var questions = await _resumeSuggestionService.SuggestInterviewQuestionsAsync(Guid.Parse(request.OwnerId), request.TargetRole);

                var data = new SuggestInterviewQuestionsReply();
                data.Questions.AddRange(questions);

                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        public override async Task<defaultReply> SuggestInterviewFeedback(SuggestInterviewFeedbackRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var answers = request.Answers.Select(a => (a.Question, a.Answer)).ToList();
                var feedbackText = await _resumeSuggestionService.SuggestInterviewFeedbackAsync(Guid.Parse(request.OwnerId), request.TargetRole, answers);

                reply.Data = Any.Pack(new SuggestInterviewFeedbackReply { FeedbackText = feedbackText });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // docs/specs/candidaturas-talent.md, 6.1
        public override async Task<defaultReply> SuggestJobFitAnalysis(SuggestJobFitAnalysisRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var result = await _resumeSuggestionService.SuggestJobFitAnalysisAsync(Guid.Parse(request.OwnerId), request.JobDescription);

                var data = new SuggestJobFitAnalysisReply
                {
                    HasScore = result.Score.HasValue,
                    Score = result.Score ?? 0,
                    Summary = result.Summary
                };
                data.MissingKeywords.AddRange(result.MissingKeywords);
                data.SuggestedAdjustments.AddRange(result.Adjustments);

                reply.Data = Any.Pack(data);
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }

        // docs/specs/candidaturas-talent.md, 6.2
        public override async Task<defaultReply> SuggestFollowUpMessage(SuggestFollowUpMessageRequest request, ServerCallContext context)
        {
            var reply = new defaultReply();
            try
            {
                var messageText = await _resumeSuggestionService.SuggestFollowUpMessageAsync(
                    Guid.Parse(request.OwnerId), request.Company, request.Role, request.DaysSinceApplied,
                    string.IsNullOrWhiteSpace(request.JobDescription) ? null : request.JobDescription);

                reply.Data = Any.Pack(new SuggestFollowUpMessageReply { MessageText = messageText });
                reply.Statuscode = Constants.SuccessStatusCode;
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error()
                {
                    Message = e.Message
                };
            }
            return reply;
        }
    }
}
