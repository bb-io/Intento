using Apps.Intento.Actions;
using Apps.Intento.Api;
using Apps.Intento.Model.Request;
using Apps.Intento.Polling;
using Apps.Intento.Service;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Files;
using Blackbird.Applications.Sdk.Common.Polling;
using Newtonsoft.Json;
using Tests.Intento.Base;

namespace Tests.Intento;

[TestClass]
public class IntentoLqaApiIntegrationTests : TestBase
{
    private const string SmallFile = "3 random sentences_en_uk_ua (4).xlf";

    [TestMethod]
    public async Task Service_GoodTranslation_ScoresHigh()
    {
        var client = new IntentoClient(Creds);

        var id = await IntentoLqaApiService.SubmitAsync(
            client,
            "Save your changes before closing the document.",
            "Speichern Sie Ihre Änderungen, bevor Sie das Dokument schließen.",
            "en", "de-DE", null);
        var results = await IntentoLqaApiService.WaitForOperationsAsync(client, [id]);

        Console.WriteLine(JsonConvert.SerializeObject(results[id]));
        Assert.IsTrue(results[id].Score >= 90, $"Unexpected score {results[id].Score}");
        Assert.AreEqual("low", results[id].ScoreType);
    }

    [TestMethod]
    public async Task Service_UnrelatedTranslation_ScoresRisky()
    {
        var client = new IntentoClient(Creds);

        var id = await IntentoLqaApiService.SubmitAsync(
            client,
            "Save your changes before closing the document.",
            "Der Hund schläft im Garten unter dem Baum.",
            "en", "de", null);
        var results = await IntentoLqaApiService.WaitForOperationsAsync(client, [id]);

        Assert.AreEqual("risky", results[id].ScoreType);
        Assert.IsTrue(results[id].Score <= 20, $"Unexpected score {results[id].Score}");
    }

    [TestMethod]
    public async Task Service_RepeatedSegments_ShareOneOperation()
    {
        var client = new IntentoClient(Creds);
        var item = new IntentoLqaApiItem("Open the file.", "Öffnen Sie die Datei.", "en", "de");

        var ids = await IntentoLqaApiService.SubmitManyAsync(client, [item, item, item], null);

        Assert.AreEqual(3, ids.Count);
        Assert.AreEqual(1, ids.Distinct().Count());
    }

    [TestMethod]
    public async Task Service_UnknownWorkflowId_ThrowsMisconfigurationWithReason()
    {
        var client = new IntentoClient(Creds);

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(async () =>
        {
            var id = await IntentoLqaApiService.SubmitAsync(
                client, "Save.", "Speichern.", "en", "de", "e6f64e7f904c42fb8df72f51ff77552d");
            await IntentoLqaApiService.WaitForOperationsAsync(client, [id]);
        });

        Console.WriteLine(ex.Message);
        StringAssert.Contains(ex.Message, "not found");
    }

    [TestMethod]
    public async Task Service_UnsupportedLanguage_ThrowsMisconfiguration()
    {
        var client = new IntentoClient(Creds);

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(async () =>
        {
            var id = await IntentoLqaApiService.SubmitAsync(client, "Save.", "Speichern.", "en", "xx", null);
            await IntentoLqaApiService.WaitForOperationsAsync(client, [id]);
        });

        Console.WriteLine(ex.Message);
        StringAssert.Contains(ex.Message, "constraint");
    }

    [TestMethod]
    public async Task ReviewFile_IsSuccess()
    {
        var actions = new ReviewActions(InvocationContext, FileManager);

        var result = await actions.ReviewFileWithIntentoLqa(new ReviewFileWithIntentoLqaRequest
        {
            File = new FileReference { Name = SmallFile },
            SourceLanguage = "en",
            TargetLanguage = "uk",
            TextScoreThreshold = "moderate"
        });

        Console.WriteLine(JsonConvert.SerializeObject(result));
        Assert.IsTrue(result.TotalSegmentsProcessed > 0);
    }

    private static FileReference MakeDownloadable(FileReference uploaded)
    {
        var testFiles = Path.Combine(
            Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory)!.Parent!.Parent!.Parent!.FullName, "TestFiles");
        var name = $"bg_{Guid.NewGuid():N}_{uploaded.Name}";
        File.Copy(Path.Combine(testFiles, "Output", uploaded.Name), Path.Combine(testFiles, "Input", name));

        return new FileReference { Name = name, ContentType = uploaded.ContentType };
    }

    private static void Cleanup(FileReference file)
    {
        var testFiles = Path.Combine(
            Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory)!.Parent!.Parent!.Parent!.FullName, "TestFiles");
        File.Delete(Path.Combine(testFiles, "Input", file.Name));
    }

    [TestMethod]
    public async Task BackgroundFlow_SubmitPollDownload_IsSuccess()
    {
        var actions = new ReviewActions(InvocationContext, FileManager);
        var polling = new IntentoLqaPollingList(InvocationContext);

        var started = await actions.ReviewFileWithIntentoLqaBackground(
            new ReviewFileWithIntentoLqaBackgroundRequest
            {
                File = new FileReference { Name = SmallFile },
                SourceLanguage = "en",
                TargetLanguage = "uk"
            });
        Console.WriteLine(JsonConvert.SerializeObject(started));
        var transformationFile = MakeDownloadable(started.File);
        Assert.IsTrue(started.OperationIds.Any());

        var pollInput = new OnIntentoLqaSegmentReviewFinishedRequest { OperationIds = started.OperationIds };
        var first = await polling.OnIntentoLqaSegmentReviewFinished(new PollingEventRequest<IntentoLqaReviewMemory>(), pollInput);
        Assert.IsFalse(first.FlyBird, "The first poll only records state.");

        var memory = first.Memory;
        var flew = false;
        for (var i = 0; i < 60 && !flew; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            var poll = await polling.OnIntentoLqaSegmentReviewFinished(
                new PollingEventRequest<IntentoLqaReviewMemory> { Memory = memory }, pollInput);
            memory = poll.Memory;
            flew = poll.FlyBird;
        }

        Assert.IsTrue(flew, "The event never triggered.");

        var again = await polling.OnIntentoLqaSegmentReviewFinished(
            new PollingEventRequest<IntentoLqaReviewMemory> { Memory = memory }, pollInput);
        Assert.IsFalse(again.FlyBird, "The event must trigger only once.");

        var downloaded = await actions.DownloadBackgroundIntentoReview(
            new DownloadBackgroundIntentoReviewRequest
            {
                File = transformationFile,
                TextScoreThreshold = "moderate"
            });

        Console.WriteLine(JsonConvert.SerializeObject(downloaded));
        Assert.AreEqual(started.TotalSegmentsSentForReview, downloaded.TotalSegmentsProcessed);
        Cleanup(transformationFile);
    }

    [TestMethod]
    public async Task Download_BeforeFinished_ExplainsToWait()
    {
        var actions = new ReviewActions(InvocationContext, FileManager);

        var started = await actions.ReviewFileWithIntentoLqaBackground(
            new ReviewFileWithIntentoLqaBackgroundRequest
            {
                File = new FileReference { Name = SmallFile },
                SourceLanguage = "en",
                TargetLanguage = "uk"
            });
        var transformationFile = MakeDownloadable(started.File);

        try
        {
            var ex = await Assert.ThrowsExceptionAsync<PluginApplicationException>(() =>
                actions.DownloadBackgroundIntentoReview(new DownloadBackgroundIntentoReviewRequest
                {
                    File = transformationFile,
                    TextScoreThreshold = "moderate"
                }));

            StringAssert.Contains(ex.Message, "still running");
        }
        finally
        {
            Cleanup(transformationFile);
        }
    }
}
