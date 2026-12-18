using Apps.Intento.Constants;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Utils.Extensions.Sdk;
using Blackbird.Applications.Sdk.Utils.RestSharp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RestSharp;
using System.Net;

namespace Apps.Intento.Api;

public class IntentoClient : BlackBirdRestClient
{
    private const int MaxRetryAttempts = 5;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    public IntentoClient(IEnumerable<AuthenticationCredentialsProvider> creds) : this(creds.ToList())
    {
    }

    private IntentoClient(List<AuthenticationCredentialsProvider> creds) : base(new()
    {
        BaseUrl = ResolveBaseUrl(creds),
    })
    {
        this.AddDefaultHeader("apikey", creds.Get(CredsNames.Token).Value);
        this.AddDefaultHeader("User-Agent", "Intento.Integration.Blackbird/1.0");
    }

    public override async Task<T> ExecuteWithErrorHandling<T>(RestRequest request)
    {
        string content = (await ExecuteWithErrorHandling(request)).Content;
        T val = JsonConvert.DeserializeObject<T>(content, JsonSettings);
        if (val == null)
        {
            throw new Exception($"Could not parse {content} to {typeof(T)}");
        }

        return val;
    }

    public override async Task<RestResponse> ExecuteWithErrorHandling(RestRequest request)
    {
        RestResponse restResponse = await ExecuteAsync(request);
        if (!restResponse.IsSuccessStatusCode)
        {
            throw ConfigureErrorException(restResponse);
        }

        return restResponse;
    }

    public async Task<T> ExecuteWithRetry<T>(RestRequest request)
    {
        RestResponse response = null!;

        for (var attempt = 1; attempt <= MaxRetryAttempts; attempt++)
        {
            response = await ExecuteAsync(request);

            if (response.IsSuccessStatusCode)
                break;

            if (!IsRetryable(response) || attempt == MaxRetryAttempts)
                throw ConfigureLqaErrorException(response);

            await Task.Delay(GetRetryDelay(response, attempt));
        }

        var value = JsonConvert.DeserializeObject<T>(response.Content ?? string.Empty, JsonSettings);
        return value ?? throw new PluginApplicationException(
            $"Could not parse Intento response: {response.Content}");
    }

    protected override Exception ConfigureErrorException(RestResponse response)
    {
        return new PluginApplicationException(ExtractErrorMessage(response));
    }

    private Exception ConfigureLqaErrorException(RestResponse response)
    {
        var message = ExtractErrorMessage(response);

        return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.RequestEntityTooLarge
            ? new PluginMisconfigurationException(message)
            : new PluginApplicationException(message);
    }

    private static Uri ResolveBaseUrl(IEnumerable<AuthenticationCredentialsProvider> creds)
    {
        var url = creds.FirstOrDefault(x => x.KeyName == CredsNames.Url)?.Value;
        if (string.IsNullOrWhiteSpace(url))
            throw new PluginMisconfigurationException(
                "Region is not selected. Open the connection and select the Region (US or EU) of your Intento account.");

        return new Uri(url);
    }

    private static bool IsRetryable(RestResponse response)
    {
        var status = (int)response.StatusCode;
        return status == 0 || status == 429 || status >= 500;
    }

    private static TimeSpan GetRetryDelay(RestResponse response, int attempt)
    {
        var retryAfter = response.Headers?
            .FirstOrDefault(x => string.Equals(x.Name, "Retry-After", StringComparison.OrdinalIgnoreCase))?
            .Value?.ToString();

        if (int.TryParse(retryAfter, out var seconds) && seconds >= 0)
            return TimeSpan.FromSeconds(Math.Min(seconds, MaxRetryDelay.TotalSeconds));

        var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt));
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
        var delay = backoff + jitter;
        return delay > MaxRetryDelay ? MaxRetryDelay : delay;
    }

    internal static string ExtractErrorMessage(RestResponse response)
    {
        var message = response.Content ?? response.ErrorMessage ?? $"HTTP {(int)response.StatusCode}";

        try
        {
            var json = JToken.Parse(response.Content!);

            var apiErrorMessage = json["error"]?["message"]?.ToString()
                ?? json["message"]?.ToString();
            var apiErrorCode = json["error"]?["code"]?.ToString();

            var reason = json["error"]?["provider"]?["response"]?["body"]?["error"]?.ToString()
                ?? json["error"]?["data"]?[0]?["response"]?["body"]?["error"]?.ToString();

            if (!string.IsNullOrWhiteSpace(apiErrorMessage))
            {
                message = string.IsNullOrWhiteSpace(apiErrorCode)
                    ? apiErrorMessage
                    : $"{apiErrorCode}: {apiErrorMessage}";

                if (!string.IsNullOrWhiteSpace(reason))
                    message += $". {reason}";
            }
        }
        catch
        {
        }

        return message;
    }
}
