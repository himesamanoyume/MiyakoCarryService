using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MiyakoCarryService.Assistant.Models.Providers
{
    public sealed class XfyunIatResponse
    {
        [JsonPropertyName("code")]
        public int? Code { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; }

        [JsonPropertyName("data")]
        public XfyunIatResponseData Data { get; set; }
    }

    public sealed class XfyunIatResponseData
    {
        [JsonPropertyName("result")]
        public XfyunIatResult Result { get; set; }
    }

    public sealed class XfyunIatResult
    {
        [JsonPropertyName("rg")]
        public List<XfyunIatRg> Rg { get; set; }
    }

    public sealed class XfyunIatRg
    {
        [JsonPropertyName("v")]
        public string V { get; set; }
    }

    public sealed class GoogleSpeechResponse
    {
        [JsonPropertyName("results")]
        public List<GoogleSpeechResult> Results { get; set; }
    }

    public sealed class GoogleSpeechResult
    {
        [JsonPropertyName("alternatives")]
        public List<GoogleSpeechAlternative> Alternatives { get; set; }
    }

    public sealed class GoogleSpeechAlternative
    {
        [JsonPropertyName("transcript")]
        public string Transcript { get; set; }
    }

    public sealed class BaiduAsrResponse
    {
        [JsonPropertyName("err_no")]
        public int? ErrNo { get; set; }

        [JsonPropertyName("err_msg")]
        public string ErrMsg { get; set; }

        [JsonPropertyName("result")]
        public List<string> Result { get; set; }
    }

    public sealed class BaiduTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; }
    }

    public sealed class TencentAsrResponse
    {
        [JsonPropertyName("Response")]
        public TencentAsrResponseBody Response { get; set; }
    }

    public sealed class TencentAsrResponseBody
    {
        [JsonPropertyName("Error")]
        public TencentAsrError Error { get; set; }

        [JsonPropertyName("Result")]
        public string Result { get; set; }
    }

    public sealed class TencentAsrError
    {
        [JsonPropertyName("Code")]
        public string Code { get; set; }

        [JsonPropertyName("Message")]
        public string Message { get; set; }
    }

    public sealed class AliyunTokenResponse
    {
        [JsonPropertyName("Token")]
        public AliyunToken Token { get; set; }
    }

    public sealed class AliyunToken
    {
        [JsonPropertyName("Id")]
        public string Id { get; set; }
    }

    public sealed class AliyunNlsResponse
    {
        [JsonPropertyName("status")]
        public int? Status { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; }

        [JsonPropertyName("result")]
        public string Result { get; set; }
    }

    public sealed class AzureSpeechResponse
    {
        [JsonPropertyName("RecognitionStatus")]
        public string RecognitionStatus { get; set; }

        [JsonPropertyName("DisplayText")]
        public string DisplayText { get; set; }
    }

    public sealed class VolcIatResponse
    {
        [JsonPropertyName("code")]
        public int? Code { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; }

        [JsonPropertyName("result")]
        public string Result { get; set; }
    }

    public sealed class OpenAiSttResponse
    {
        [JsonPropertyName("text")]
        public string Text { get; set; }
    }
}