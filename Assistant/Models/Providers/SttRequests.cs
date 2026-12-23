using System.Text.Json.Serialization;

namespace MiyakoCarryService.Assistant.Models.Providers
{
    public sealed class XfyunIatRequest
    {
        [JsonPropertyName("common")]
        public XfyunIatCommon Common { get; set; }

        [JsonPropertyName("business")]
        public XfyunIatBusiness Business { get; set; }

        [JsonPropertyName("data")]
        public XfyunIatData Data { get; set; }
    }

    public sealed class XfyunIatCommon
    {
        [JsonPropertyName("app_id")]
        public string AppId { get; set; }
    }

    public sealed class XfyunIatBusiness
    {
        [JsonPropertyName("aue")]
        public string Aue { get; set; }

        [JsonPropertyName("auf")]
        public string Auf { get; set; }

        [JsonPropertyName("vad_eos")]
        public int? VadEos { get; set; }

        [JsonPropertyName("domain")]
        public string Domain { get; set; }

        [JsonPropertyName("language")]
        public string Language { get; set; }
    }

    public sealed class XfyunIatData
    {
        [JsonPropertyName("audio")]
        public string Audio { get; set; }

        [JsonPropertyName("sample_rate")]
        public int? SampleRate { get; set; }
    }

    public sealed class GoogleSpeechRequest
    {
        [JsonPropertyName("config")]
        public GoogleSpeechConfig Config { get; set; }

        [JsonPropertyName("audio")]
        public GoogleSpeechAudio Audio { get; set; }
    }

    public sealed class GoogleSpeechConfig
    {
        [JsonPropertyName("encoding")]
        public string Encoding { get; set; }

        [JsonPropertyName("sampleRateHertz")]
        public int? SampleRateHertz { get; set; }

        [JsonPropertyName("languageCode")]
        public string LanguageCode { get; set; }
    }

    public sealed class GoogleSpeechAudio
    {
        [JsonPropertyName("content")]
        public string Content { get; set; }
    }

    public sealed class BaiduAsrRequest
    {
        [JsonPropertyName("format")]
        public string Format { get; set; }

        [JsonPropertyName("rate")]
        public int? Rate { get; set; }

        [JsonPropertyName("channel")]
        public int? Channel { get; set; }

        [JsonPropertyName("cuid")]
        public string Cuid { get; set; }

        [JsonPropertyName("token")]
        public string Token { get; set; }

        [JsonPropertyName("speech")]
        public string Speech { get; set; }
    }

    public sealed class TencentAsrRequest
    {
        [JsonPropertyName("ProjectId")]
        public int? ProjectId { get; set; }

        [JsonPropertyName("SubServiceType")]
        public string SubServiceType { get; set; }

        [JsonPropertyName("EngSerViceType")]
        public string EngSerViceType { get; set; }

        [JsonPropertyName("SourceType")]
        public int? SourceType { get; set; }

        [JsonPropertyName("VoiceFormat")]
        public string VoiceFormat { get; set; }

        [JsonPropertyName("Data")]
        public string Data { get; set; }

        [JsonPropertyName("FilterDirty")]
        public int? FilterDirty { get; set; }

        [JsonPropertyName("FilterModal")]
        public int? FilterModal { get; set; }

        [JsonPropertyName("ConvertNumMode")]
        public int? ConvertNumMode { get; set; }
    }
}