using Apps.Intento.Api;
using Apps.Intento.Constants;
using Apps.Intento.Model.Dto;
using Apps.Intento.Utils;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RestSharp;
using System.Text;

namespace Apps.Intento.Service;

public static class IntentoLqaApiService
{
    public static async Task<string> SubmitAsync(
        IntentoClient client,
        string sourceText,
        string targetText,
        string sourceLanguage,
        string targetLanguage,
        string? workflowId)
    {
        ValidateTextSize(sourceText, "Source");
        ValidateTextSize(targetText, "Target");

        var context = new JObject
        {
            ["text"] = sourceText,
            ["target"] = targetText,
            ["from"] = IntentoLqaLanguageMapper.ToIntentoCode(sourceLanguage),
            ["to"] = IntentoLqaLanguageMapper.ToIntentoCode(targetLanguage)
        };

        if (!string.IsNullOrWhiteSpace(workflowId))
            context["pipeline"] = workflowId.Trim();

        var payload = new JObject
        {
            ["context"] = context,
            ["service"] = new JObject
            {
                ["async"] = true,
                ["provider"] = IntentoLqaApiConstants.ProviderId
            }
        };

        var request = new RestRequest(IntentoLqaApiConstants.EvaluatePath, Method.Post);
        request.AddStringBody(payload.ToString(Formatting.None), ContentType.Json);

        var response = await client.ExecuteWithRetry<IntentoLqaApiSubmitResponseDto>(request);
        if (string.IsNullOrWhiteSpace(response.Id))
            throw new PluginApplicationException("Intento did not return an operation ID.");

        return response.Id;
    }

    public static Task<IntentoLqaApiOperationDto> GetOperationAsync(IntentoClient client, string operationId)
    {
        var request = new RestRequest($"/operations/{operationId}", Method.Get);
        return client.ExecuteWithRetry<IntentoLqaApiOperationDto>(request);
    }

    public static IntentoLqaApiResultDto? TryGetResult(IntentoLqaApiOperationDto operation, string operationId)
    {
        if (!operation.Done)
            return null;

        if (operation.Error != null && operation.Error.Type != JTokenType.Null)
            throw CreateOperationException(operation.Error, operationId);

        var result = operation.Response?.FirstOrDefault()?.Results?.FirstOrDefault();
        if (result == null)
            throw new PluginApplicationException(
                $"Intento LQA operation {operationId} finished without a result.");

        return result;
    }

    public static async Task<IReadOnlyList<string>> SubmitManyAsync(
        IntentoClient client,
        IReadOnlyList<IntentoLqaApiItem> items,
        string? workflowId)
    {
        var uniqueItems = new Dictionary<string, IntentoLqaApiItem>();
        foreach (var item in items)
            uniqueItems.TryAdd(item.CacheKey, item);

        var operationByKey = new Dictionary<string, string>();
        using var gate = new SemaphoreSlim(IntentoLqaApiConstants.MaxParallelRequests);

        var submissions = uniqueItems.Select(async pair =>
        {
            await gate.WaitAsync();
            try
            {
                var item = pair.Value;
                var id = await SubmitAsync(
                    client, item.SourceText, item.TargetText, item.SourceLanguage, item.TargetLanguage, workflowId);
                lock (operationByKey)
                    operationByKey[pair.Key] = id;
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(submissions);

        return items.Select(x => operationByKey[x.CacheKey]).ToList();
    }

    public static async Task<Dictionary<string, IntentoLqaApiResultDto>> CheckOperationsAsync(
        IntentoClient client,
        IEnumerable<string> operationIds)
    {
        var finished = new Dictionary<string, IntentoLqaApiResultDto>();
        using var gate = new SemaphoreSlim(IntentoLqaApiConstants.MaxParallelRequests);

        var checks = operationIds.Distinct().Select(async id =>
        {
            await gate.WaitAsync();
            try
            {
                var operation = await GetOperationAsync(client, id);
                var result = TryGetResult(operation, id);
                if (result != null)
                    lock (finished)
                        finished[id] = result;
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(checks);
        return finished;
    }

    public static async Task<Dictionary<string, IntentoLqaApiResultDto>> WaitForOperationsAsync(
        IntentoClient client,
        IEnumerable<string> operationIds)
    {
        var results = new Dictionary<string, IntentoLqaApiResultDto>();
        var pending = operationIds.Distinct().ToList();

        while (pending.Count > 0)
        {
            var finished = await CheckOperationsAsync(client, pending);
            foreach (var pair in finished)
                results[pair.Key] = pair.Value;

            pending = pending.Where(x => !finished.ContainsKey(x)).ToList();
            if (pending.Count > 0)
                await Task.Delay(IntentoLqaApiConstants.PollInterval);
        }

        return results;
    }

    private static void ValidateTextSize(string text, string name)
    {
        if (Encoding.UTF8.GetByteCount(text) > IntentoLqaApiConstants.MaxTextBytes)
            throw new PluginMisconfigurationException(
                $"{name} text is larger than {IntentoLqaApiConstants.MaxTextBytes} bytes, which is the IntentoLQA limit per segment.");
    }

    private static Exception CreateOperationException(JToken error, string operationId)
    {
        var inner = error["data"]?[0]?["response"]?["body"]?["error"] ?? error;

        var reason = inner.Type == JTokenType.String
            ? inner.ToString()
            : inner["provider"]?["response"]?["body"]?["error"]?.ToString()
              ?? inner["message"]?.ToString()
              ?? inner.ToString(Formatting.None);

        var code = inner.Type == JTokenType.Object ? inner["code"]?.ToString() : error["code"]?.ToString();
        var message = $"Intento LQA operation {operationId} failed: {reason}";

        return int.TryParse(code, out var status) && status is >= 400 and < 500 && status != 429
            ? new PluginMisconfigurationException(message)
            : new PluginApplicationException(message);
    }
}

public sealed record IntentoLqaApiItem(
    string SourceText,
    string TargetText,
    string SourceLanguage,
    string TargetLanguage)
{
    public string CacheKey => $"{SourceLanguage}|{TargetLanguage}|{SourceText}|{TargetText}";
}
