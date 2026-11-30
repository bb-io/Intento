using Apps.Intento.Api;
using Apps.Intento.Model.Dto;
using Blackbird.Applications.Sdk.Common.Exceptions;
using RestSharp;

namespace Apps.Intento.Service;

internal static class StorageActionService
{
    public static async Task<List<StorageActionListItemDto>> GetEvaluationActionsAsync(IntentoClient client)
    {
        var request = new RestRequest("/storage/action/list", Method.Get);
        var response = await client.ExecuteWithErrorHandling<StorageActionListResponseDto>(request);

        return (response.Actions ?? [])
            .Where(x =>
                !string.IsNullOrWhiteSpace(x.ActionId)
                && string.Equals(x.Type, "evaluation", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.ActionId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .ToList();
    }

    public static async Task<string> ResolveEvaluationActionIdAsync(IntentoClient client, string? actionId)
    {
        if (!string.IsNullOrWhiteSpace(actionId))
            return actionId.Trim();

        var actions = await GetEvaluationActionsAsync(client);
        return ResolveEvaluationActionId(actionId, actions);
    }

    internal static string ResolveEvaluationActionId(
        string? actionId,
        IReadOnlyCollection<StorageActionListItemDto> actions)
    {
        if (!string.IsNullOrWhiteSpace(actionId))
            return actionId.Trim();

        return actions.Count switch
        {
            1 => actions.Single().ActionId,
            0 => throw new PluginMisconfigurationException(
                "No Intento LQA evaluation actions are available for the current connection. Configure an LQA action in Intento or use a connection that has one."),
            _ => throw new PluginMisconfigurationException(
                $"Multiple Intento LQA evaluation actions are available for the current connection ({actions.Count}). Select LQA action explicitly.")
        };
    }
}
