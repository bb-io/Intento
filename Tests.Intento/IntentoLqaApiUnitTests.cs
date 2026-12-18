using Apps.Intento.Api;
using Apps.Intento.Connections;
using Apps.Intento.Constants;
using Apps.Intento.Model.Dto;
using Apps.Intento.Utils;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using RestSharp;

namespace Tests.Intento;

[TestClass]
public class IntentoLqaApiUnitTests
{
    [TestMethod]
    [DataRow("de-DE", "de")]
    [DataRow("pt-BR", "pt")]
    [DataRow("zh-Hans", "zh")]
    [DataRow("en_US", "en")]
    [DataRow("ES", "es")]
    [DataRow(" fr ", "fr")]
    public void LanguageMapper_ReturnsTwoLetterCode(string input, string expected)
    {
        Assert.AreEqual(expected, IntentoLqaLanguageMapper.ToIntentoCode(input));
    }

    [TestMethod]
    public void LanguageMapper_EmptyLanguage_IsMisconfiguration()
    {
        Assert.ThrowsException<PluginMisconfigurationException>(() => IntentoLqaLanguageMapper.ToIntentoCode(" "));
    }

    [TestMethod]
    public void Client_UsesSelectedRegionUrl()
    {
        var eu = new[]
        {
            new AuthenticationCredentialsProvider(CredsNames.Token, "t"),
            new AuthenticationCredentialsProvider(CredsNames.Url, Urls.Eu)
        };

        Assert.AreEqual(new Uri(Urls.Eu), new IntentoClient(eu).Options.BaseUrl);
    }

    [TestMethod]
    public void Client_WithoutRegion_IsMisconfiguration()
    {
        var noRegion = new[] { new AuthenticationCredentialsProvider(CredsNames.Token, "t") };

        Assert.ThrowsException<PluginMisconfigurationException>(() => new IntentoClient(noRegion));
    }

    [TestMethod]
    public void ConnectionDefinition_OffersTokenAndRegionWithUrlValues()
    {
        var properties = new ConnectionDefinition().ConnectionPropertyGroups.Single().ConnectionProperties.ToList();

        CollectionAssert.AreEqual(
            new[] { CredsNames.Token, CredsNames.Url },
            properties.Select(x => x.Name).ToArray());
        CollectionAssert.AreEqual(
            new[] { Urls.Us, Urls.Eu },
            properties.Single(x => x.Name == CredsNames.Url).DataItems!.Select(x => x.Value).ToArray());
    }

    [TestMethod]
    public void ApiScore_IsAlwaysDividedBy100()
    {
        var one = IntentoLqaEvaluationHelper.ResolveApiResult(new IntentoLqaApiResultDto { Score = 1, ScoreType = "risky" });
        var full = IntentoLqaEvaluationHelper.ResolveApiResult(new IntentoLqaApiResultDto { Score = 100, ScoreType = "low" });
        var zero = IntentoLqaEvaluationHelper.ResolveApiResult(new IntentoLqaApiResultDto { Score = 0, ScoreType = "risky" });

        Assert.AreEqual(0.01, one.NormalizedScore!.Value, 0.0001);
        Assert.AreEqual(1.0, full.NormalizedScore!.Value, 0.0001);
        Assert.AreEqual(0.0, zero.NormalizedScore!.Value, 0.0001);
        Assert.AreEqual("low", full.ScoreType);
    }

    [TestMethod]
    public void ErrorMessage_SyncUnknownWorkflow_IncludesReason()
    {
        var response = new RestResponse
        {
            Content = """
                {"error":{"intent":"ai.text.lqa","code":413,"message":"Invalid parameters",
                "provider":{"id":"x","response":{"code":413,"message":"Invalid parameters",
                "body":{"done":true,"error":"LQA workflow could not be started: Item is not found"}}}},"id":"d6f"}
                """
        };

        var message = IntentoClient.ExtractErrorMessage(response);

        StringAssert.Contains(message, "Invalid parameters");
        StringAssert.Contains(message, "Item is not found");
    }

    [TestMethod]
    public void ErrorMessage_WrongApiKey_ReadsTopLevelMessage()
    {
        var response = new RestResponse { Content = """{"message":"Invalid authentication credentials","request_id":"4b"}""" };

        StringAssert.Contains(IntentoClient.ExtractErrorMessage(response), "Invalid authentication credentials");
    }

    [TestMethod]
    public void ErrorMessage_AsyncOperationError_ReadsDataBody()
    {
        var response = new RestResponse
        {
            Content = """
                {"error":{"code":413,"message":"Invalid parameters",
                "data":[{"response":{"body":{"error":"LQA workflow could not be started: Item is not found"}}}]}}
                """
        };

        StringAssert.Contains(IntentoClient.ExtractErrorMessage(response), "Item is not found");
    }
}
