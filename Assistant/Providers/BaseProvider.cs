
using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiyakoCarryService.Assistant.Models;
using MiyakoCarryService.Assistant.Utils;
using MiyakoCarryService.Client.Extensions;

namespace MiyakoCarryService.Assistant.Providers
{
    public abstract class BaseProvider
    {
        protected string ProviderTag
        {
            get
            {
                return field ??= GetType().Name;
            }
        }

        protected virtual string ProviderDisplayName => ProviderTag;

        public sealed class PostResponse
        {
            public string ResponseText;
            public int? HttpStatus;
            public string ErrorBody;
            public string Error;

            public bool IsSuccess
            {
                get { return Error == null; }
            }
        }

        public string SafeTrim(string s, int max)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }

        protected static CancellationTokenSource CreateTimeoutCts(int timeoutSec, CancellationToken cancellationToken)
        {
            var timeout = timeoutSec > 0 ? TimeSpan.FromSeconds(timeoutSec) : TimeSpan.FromSeconds(30);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            return cts;
        }

        /// <summary>
        /// DTO 序列化设置：忽略未赋值的可空字段。
        /// </summary>
        protected static readonly JsonSerializerOptions JsonSettings = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        protected static T DeserializeJson<T>(string json) where T : class
        {
            return JsonSerializer.Deserialize<T>(json, JsonSettings);
        }

        protected async Task<PostResponse> SendJsonAsync<TBody>(
            string endpoint,
            TBody body,
            ProviderSettings settings,
            CancellationToken cancellationToken,
            Action<HttpRequestMessage> configureRequest = null,
            int truncateLen = 320)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(body, JsonSettings), Encoding.UTF8, "application/json"),
            };
            return await SendAsync(request, settings, cancellationToken, configureRequest, truncateLen).ConfigureAwait(false);
        }

        protected async Task<PostResponse> SendRawAsync(
            string endpoint,
            byte[] content,
            string contentType,
            ProviderSettings settings,
            CancellationToken cancellationToken,
            Action<HttpRequestMessage> configureRequest = null,
            int truncateLen = 240)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(content),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            return await SendAsync(request, settings, cancellationToken, configureRequest, truncateLen).ConfigureAwait(false);
        }

        protected async Task<PostResponse> SendAsync(
            HttpRequestMessage request,
            ProviderSettings settings,
            CancellationToken cancellationToken,
            Action<HttpRequestMessage> configureRequest = null,
            int truncateLen = 320)
        {
            configureRequest?.Invoke(request);
            var client = AssistantHttpClient.WithTimeout();
            using var cts = CreateTimeoutCts(settings.TimeoutSec, cancellationToken);

            try
            {
                using var response = await client.SendAsync(request, cts.Token).ConfigureAwait(false);
                var responseString = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return new PostResponse
                    {
                        HttpStatus = (int)response.StatusCode,
                        ErrorBody = responseString,
                        Error = $"{ProviderTag} HTTP {response.StatusCode}: {SafeTrim(responseString, truncateLen)}",
                    };
                }
                return new PostResponse { ResponseText = responseString };
            }
            catch (OperationCanceledException)
            {
                return new PostResponse { Error = string.Format(Locales.HTTP_REQUEST_TIMEOUT.McsLocalized(), ProviderDisplayName) };
            }
            catch (Exception ex)
            {
                return new PostResponse { Error = string.Format(Locales.HTTP_EXCEPTION.McsLocalized(), ProviderDisplayName, ex.Message) };
            }
        }
    }
}
