using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiyakoCarryService.Assistant.Models.Providers
{
    public sealed class LlmIntentJson
    {
        [JsonPropertyName("command")]
        public string Command { get; set; }

        [JsonPropertyName("selector")]
        public string Selector { get; set; }

        [JsonPropertyName("targetIndex")]
        public JsonElement? TargetIndex { get; set; }

        [JsonPropertyName("targetIndices")]
        public List<JsonElement> TargetIndices { get; set; }

        [JsonPropertyName("targetCodeName")]
        public string TargetCodeName { get; set; }

        [JsonPropertyName("targetCodeNames")]
        public List<string> TargetCodeNames { get; set; }

        [JsonPropertyName("aimingBodyPart")]
        public string AimingBodyPart { get; set; }

        [JsonPropertyName("optionIndex")]
        public JsonElement? OptionIndex { get; set; }

        [JsonPropertyName("replyText")]
        public string ReplyText { get; set; }

        [JsonPropertyName("error")]
        public string Error { get; set; }
    }
}