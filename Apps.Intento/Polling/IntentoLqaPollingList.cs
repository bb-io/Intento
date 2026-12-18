using Apps.Intento.Model.Request;
using Apps.Intento.Model.Response;
using Apps.Intento.Service;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.Sdk.Common.Polling;

namespace Apps.Intento.Polling;

[PollingEventList]
public class IntentoLqaPollingList(InvocationContext invocationContext) : IntentoInvocable(invocationContext)
{
    [PollingEvent(
        "On background review with Intento LQA finished",
        "Triggered when all provided IntentoLQA operations have finished.")]
    public async Task<PollingEventResponse<IntentoLqaReviewMemory, IntentoLqaPollingResponse>> OnIntentoLqaSegmentReviewFinished(
        PollingEventRequest<IntentoLqaReviewMemory> request,
        [PollingEventParameter] OnIntentoLqaSegmentReviewFinishedRequest input)
    {
        var operationIds = (input.OperationIds ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (operationIds.Count == 0)
            throw new PluginMisconfigurationException("At least one operation ID must be provided.");

        var now = DateTime.UtcNow;
        var triggered = request.Memory?.Triggered ?? false;

        if (request.Memory is null)
            return NoFlight(now, operationIds, triggered);

        var pending = request.Memory.PendingOperationIds is { } remembered
            ? remembered.Where(operationIds.Contains).ToList()
            : operationIds;

        var finished = await IntentoLqaApiService.CheckOperationsAsync(Client, pending);
        pending = pending.Where(x => !finished.ContainsKey(x)).ToList();

        if (pending.Count > 0)
            return NoFlight(now, pending, triggered);

        return new()
        {
            FlyBird = !triggered,
            Result = new IntentoLqaPollingResponse { OperationIds = operationIds },
            Memory = new()
            {
                LastPollingTime = now,
                Triggered = true,
                PendingOperationIds = []
            }
        };
    }

    private static PollingEventResponse<IntentoLqaReviewMemory, IntentoLqaPollingResponse> NoFlight(
        DateTime pollingTime,
        List<string> pending,
        bool triggered)
    {
        return new()
        {
            FlyBird = false,
            Memory = new()
            {
                LastPollingTime = pollingTime,
                Triggered = triggered,
                PendingOperationIds = pending
            }
        };
    }
}
