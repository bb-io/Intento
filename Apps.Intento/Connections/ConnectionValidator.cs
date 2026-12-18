using Apps.Intento.Api;
using Apps.Intento.Constants;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Connections;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Invocation;
using RestSharp;
using System.Net;

namespace Apps.Intento.Connections;

public class ConnectionValidator(InvocationContext invocationContext) : BaseInvocable(invocationContext), IConnectionValidator
{
    public async ValueTask<ConnectionValidationResponse> ValidateConnection(
        IEnumerable<AuthenticationCredentialsProvider> authenticationCredentialsProviders,
        CancellationToken cancellationToken)
    {
        try
        {
            var client = new IntentoClient(authenticationCredentialsProviders);
            var response = await client.ExecuteAsync(
                new RestRequest(IntentoLqaApiConstants.EvaluatePath, Method.Get),
                cancellationToken);

            if (response.StatusCode is HttpStatusCode.BadRequest
                or HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden)
            {
                return new()
                {
                    IsValid = false,
                    Message = $"{IntentoClient.ExtractErrorMessage(response)} " +
                              "Check the API token and that the selected region matches your Intento account."
                };
            }
        }
        catch (PluginMisconfigurationException ex)
        {
            return new() { IsValid = false, Message = ex.Message };
        }
        catch
        {
            return new() { IsValid = true };
        }

        return new() { IsValid = true };
    }
}
