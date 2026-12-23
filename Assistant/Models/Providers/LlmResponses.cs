using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MiyakoCarryService.Assistant.Models.Providers
{
    public sealed class OpenAiChatResponse
    {
        [JsonPropertyName("choices")]
        public List<OpenAiChoice> Choices { get; set; }

        [JsonPropertyName("base_resp")]
        public MiniMaxBaseResp BaseResp { get; set; }
    }

    public sealed class OpenAiChoice
    {
        [JsonPropertyName("message")]
        public OpenAiChoiceMessage Message { get; set; }
    }

    public sealed class OpenAiChoiceMessage
    {
        [JsonPropertyName("content")]
        public string Content { get; set; }
    }

    public sealed class MiniMaxBaseResp
    {
        [JsonPropertyName("status_code")]
        public int? StatusCode { get; set; }

        [JsonPropertyName("status_msg")]
        public string StatusMsg { get; set; }
    }

    public sealed class AnthropicMessagesResponse
    {
        [JsonPropertyName("content")]
        public List<AnthropicTextContent> Content { get; set; }
    }

    public sealed class DashScopeGenerationResponse
    {
        [JsonPropertyName("output")]
        public DashScopeOutput Output { get; set; }
    }

    public sealed class DashScopeOutput
    {
        [JsonPropertyName("text")]
        public string Text { get; set; }
    }

    public sealed class GeminiGenerateContentResponse
    {
        [JsonPropertyName("candidates")]
        public List<GeminiCandidate> Candidates { get; set; }
    }

    public sealed class GeminiCandidate
    {
        [JsonPropertyName("content")]
        public GeminiCandidateContent Content { get; set; }
    }

    public sealed class GeminiCandidateContent
    {
        [JsonPropertyName("parts")]
        public List<GeminiPart> Parts { get; set; }
    }
}