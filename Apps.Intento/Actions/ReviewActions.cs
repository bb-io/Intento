using Apps.Intento.Model.Dto;
using Apps.Intento.Model.Request;
using Apps.Intento.Model.Response;
using Apps.Intento.Service;
using Apps.Intento.Utils;
using Apps.Intento.Constants;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Actions;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.SDK.Blueprints;
using Blackbird.Applications.SDK.Extensions.FileManagement.Interfaces;
using Blackbird.Filters.Constants;
using Blackbird.Filters.Enums;
using Blackbird.Filters.Extensions;
using Blackbird.Filters.Transformations;
using Blackbird.Filters.Bilingual.Xliff1;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RestSharp;

namespace Apps.Intento.Actions;

[ActionList("Review")]
public class ReviewActions(InvocationContext invocationContext, IFileManagementClient fileManagement)
    : IntentoInvocable(invocationContext)
{
    [BlueprintActionDefinition(BlueprintAction.ReviewText)]
    [Action("Review text", Description = "Review translation quality for source and target text using IntentoQA")]
    public async Task<ReviewTextResponse> ReviewText([ActionParameter] ReviewTextRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.SourceText))
            throw new PluginMisconfigurationException("Source text is required.");

        if (string.IsNullOrWhiteSpace(input.TargetText))
            throw new PluginMisconfigurationException("Target text is required.");

        if (string.IsNullOrWhiteSpace(input.TargetLanguage))
            throw new PluginMisconfigurationException("Target language is required.");

        if (string.IsNullOrWhiteSpace(input.Model))
            throw new PluginMisconfigurationException("Model is required.");

        var request = new RestRequest("/evaluate/score", Method.Post);

        var body = RequestBuilder.BuildReviewTextPayload(
            input.SourceText,
            input.TargetText,
            input.TargetLanguage,
            input.Model,
            itemize: false);

        request.AddStringBody(body, ContentType.Json);

        var operation = await Client.ExecuteWithErrorHandling<OperationCreatedResponseDto>(request);

        if (string.IsNullOrWhiteSpace(operation.Id))
            throw new PluginApplicationException("Intento did not return operation id.");

        var score = await PollReviewTextScore(operation.Id);

        return new ReviewTextResponse
        {
            Score = (float)score,
            IsAboveThreshold = input.ScoreThreshold.HasValue ? score >= input.ScoreThreshold.Value : null
        };
    }

    [BlueprintActionDefinition(BlueprintAction.ReviewFile)]
    [Action("Review", Description = "Review translation quality for a file using IntentoLQA")]
    public async Task<QualityEstimationResponse> ReviewFile([ActionParameter] ReviewFileRequest input)
    {
        if (input.File == null)
            throw new PluginMisconfigurationException("File is required.");

        var threshold = input.ScoreThreshold ?? 0.8;
        if (threshold < 0 || threshold > 1)
            throw new PluginMisconfigurationException("Score threshold must be in range 0..1.");

        if (string.IsNullOrWhiteSpace(input.Model))
            throw new PluginMisconfigurationException("Model is required.");

        using var stream = await fileManagement.DownloadAsync(input.File);
        var content = LoadTransformation(stream, input.File);
        var sourceLanguage = ResolveRequiredLanguage(
            input.SourceLanguage,
            content.SourceLanguage,
            null,
            "Source language is not defined. Provide Source language.");
        var targetLanguage = ResolveRequiredLanguage(
            input.TargetLanguage,
            content.TargetLanguage,
            null,
            "Target language is not defined. Provide Target language.");

        int processedSegmentsCount = 0;
        int finalizedSegmentsCount = 0;
        int underThresholdCount = 0;
        double totalScore = 0.0;

        bool SegmentFilter(Segment s)
        {
            if (s == null) return false;
            if (s.IsIgnorbale) return false;
            if (s.State == SegmentState.Final) return false;

            var source = LineElementMapper.RenderLine(s.Source);
            var target = LineElementMapper.RenderLine(s.Target);

            if (string.IsNullOrWhiteSpace(source)) return false;
            if (string.IsNullOrWhiteSpace(target)) return false;

            return true;
        }

        var units = content.GetUnits().ToList();

        var processed = await units
            .Batch(batchSize: 25, segmentFilter: SegmentFilter)
            .Process<double>(async batch =>
            {
                var sourceTexts = batch
                    .Select(x => LineElementMapper.RenderLine(x.Segment.Source))
                    .ToList();

                var targetTexts = batch
                    .Select(x => LineElementMapper.RenderLine(x.Segment.Target))
                    .ToList();

                var scores = await ReviewBatchViaScoreEndpoint(
                    sourceTexts,
                    targetTexts,
                    targetLanguage,
                    input.Model);

                if (scores.Count != sourceTexts.Count)
                {
                    scores = scores
                        .Take(sourceTexts.Count)
                        .Concat(Enumerable.Repeat(0.0, Math.Max(0, sourceTexts.Count - scores.Count)))
                        .ToList();
                }

                return scores;
            });

        foreach ((Unit Unit, IEnumerable<(Segment Segment, double Result)> Results) item in processed)
        {
            double unitScoreSum = 0.0;
            int unitCount = 0;

            foreach ((Segment Segment, double Result) r in item.Results)
            {
                processedSegmentsCount++;
                totalScore += r.Result;

                unitScoreSum += r.Result;
                unitCount++;

                if (r.Result >= threshold)
                {
                    r.Segment.State = SegmentState.Final;
                    finalizedSegmentsCount++;
                }
                else
                {
                    underThresholdCount++;
                }
            }

            if (unitCount > 0)
            {
                item.Unit.Quality.ProfileReference = "https://api.inten.to/evaluate/score";
                item.Unit.Quality.ScoreThreshold = threshold;
                item.Unit.Quality.Score = (float)(unitScoreSum / unitCount);
            }
        }

        var finalFile = await BuildReviewedFile(content, input);

        var avgMetric = processedSegmentsCount > 0 ? (float)(totalScore / processedSegmentsCount) : 0f;
        var pctUnder = processedSegmentsCount > 0 ? (float)underThresholdCount / processedSegmentsCount : 0f;

        return new QualityEstimationResponse
        {
            File = finalFile,
            TotalSegmentsProcessed = processedSegmentsCount,
            TotalSegmentsFinalized = finalizedSegmentsCount,
            TotalSegmentsUnderThreshhold = underThresholdCount,
            AverageMetric = avgMetric,
            PercentageSegmentsUnderThreshhold = pctUnder
        };
    }

    private async Task<List<double>> ReviewBatchViaScoreEndpoint(
        List<string> sourceTexts,
        List<string> targetTexts,
        string targetLanguage,
        string model)
    {
        var request = new RestRequest("/evaluate/score", Method.Post);

        var body = RequestBuilder.BuildReviewBatchPayload(
            sourceTexts,
            targetTexts,
            targetLanguage,
            model,
            itemize: true);

        request.AddStringBody(body, ContentType.Json);

        var operation = await Client.ExecuteWithErrorHandling<OperationCreatedResponseDto>(request);

        if (string.IsNullOrWhiteSpace(operation.Id))
            throw new PluginApplicationException("Intento did not return operation id.");

        return await PollReviewBatchScores(operation.Id);
    }

    private async Task<double> PollReviewTextScore(string operationId)
    {
        for (var i = 0; i < 60; i++)
        {
            var request = new RestRequest($"/evaluate/score/{operationId}", Method.Get);
            var status = await Client.ExecuteWithErrorHandling<ScoreOperationStatusResponseDto>(request);

            if (status.Done)
            {
                if (status.Error != null)
                    throw new PluginApplicationException($"Intento review operation failed: {status.Error}");

                var firstScore = status.Response?.Results?.Scores?.FirstOrDefault();
                if (firstScore?.Value == null)
                    throw new PluginApplicationException("Intento review operation completed but returned no score.");

                return ExtractReviewScore(firstScore.Value);
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        throw new PluginApplicationException("Intento review polling timed out.");
    }

    private async Task<List<double>> PollReviewBatchScores(string operationId)
    {
        for (var i = 0; i < 60; i++)
        {
            var request = new RestRequest($"/evaluate/score/{operationId}", Method.Get);
            var status = await Client.ExecuteWithErrorHandling<ScoreOperationStatusResponseDto>(request);

            if (status.Done)
            {
                if (status.Error != null)
                    throw new PluginApplicationException($"Intento review operation failed: {status.Error}");

                var firstScore = status.Response?.Results?.Scores?.FirstOrDefault();
                if (firstScore?.Value == null)
                    throw new PluginApplicationException("Intento review operation completed but returned no scores.");

                return ExtractSegmentScores(firstScore.Value);
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        throw new PluginApplicationException("Intento review polling timed out.");
    }

    private static double ExtractReviewScore(object value)
    {
        if (value is double d) return d;
        if (value is float f) return f;
        if (value is long l) return l;
        if (value is int i) return i;

        var token = Newtonsoft.Json.Linq.JToken.FromObject(value);

        if (token.Type == Newtonsoft.Json.Linq.JTokenType.Float ||
            token.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
        {
            return token.Value<double>();
        }

        var segmentScore = token["segment_scores"]?.FirstOrDefault();
        if (segmentScore != null)
            return segmentScore.Value<double>();

        var corpusScore = token["corpus_scores"]?.FirstOrDefault();
        if (corpusScore != null)
            return corpusScore.Value<double>();

        throw new PluginApplicationException("Unsupported score response format.");
    }

    private static List<double> ExtractSegmentScores(object value)
    {
        var token = Newtonsoft.Json.Linq.JToken.FromObject(value);

        var segmentScores = token["segment_scores"];
        if (segmentScores == null)
            throw new PluginApplicationException("Intento review operation returned no segment scores.");

        return segmentScores
            .Select(x => x.Value<double>())
            .ToList();
    }

    private static string ResolveRequiredLanguage(
        string? inputLanguage,
        string? fileLanguage,
        string? fallbackLanguage,
        string missingMessage)
    {
        if (!string.IsNullOrWhiteSpace(inputLanguage))
            return inputLanguage.Trim();

        if (!string.IsNullOrWhiteSpace(fileLanguage))
            return fileLanguage.Trim();

        if (!string.IsNullOrWhiteSpace(fallbackLanguage))
            return fallbackLanguage.Trim();

        throw new PluginMisconfigurationException(missingMessage);
    }

    private static Transformation LoadTransformation(
        Stream stream,
        Blackbird.Applications.Sdk.Common.Files.FileReference file)
    {
        var loadResult = Transformation.Load(stream, file.Name, file.ContentType);
        if (!loadResult.Success)
            throw new PluginMisconfigurationException(loadResult.Error);

        return loadResult.Value;
    }

    private async Task<Blackbird.Applications.Sdk.Common.Files.FileReference> BuildReviewedFile(
        Transformation content,
        ReviewFileRequest input)
    {
        return await OutputFileHandler.ToOutputFile(
            fileManagement,
            content,
            input.OutputFileHandling,
            input.File.Name);
    }

    [Action("Review with Intento LQA",
        Description = "Review translation quality of a bilingual file with IntentoLQA. Every segment is evaluated in its own request and the action waits until all are done. For large files use 'Review in background with Intento LQA'.")]
    public async Task<QualityEstimationResponse> ReviewFileWithIntentoLqa(
        [ActionParameter] ReviewFileWithIntentoLqaRequest input)
    {
        if (input.File == null)
            throw new PluginMisconfigurationException("File is required.");

        var thresholds = IntentoLqaApiFileProcessor.ResolveThresholds(input.ScoreThreshold, input.TextScoreThreshold);

        using var stream = await fileManagement.DownloadAsync(input.File);
        var content = LoadTransformation(stream, input.File);
        var (sourceLanguage, targetLanguage) = ResolveLanguages(content, input.SourceLanguage, input.TargetLanguage);

        var records = IntentoLqaApiFileProcessor.BuildRecords(
            content, sourceLanguage, targetLanguage, input.StateQualifiers);
        if (records.Count == 0)
            throw new PluginApplicationException("No reviewable segments were found in the file.");

        var operationIds = await SubmitRecords(records, input.WorkflowId);
        var results = await IntentoLqaApiService.WaitForOperationsAsync(Client, operationIds);

        var summary = IntentoLqaApiFileProcessor.Apply(
            records,
            results,
            thresholds,
            input.AddScoreToSegmentComment ?? true,
            input.AddErrorComments ?? true);

        return await BuildResponse(content, input.File.Name, input.OutputFileHandling, summary);
    }

    [Action("Review in background with Intento LQA",
        Description = "Submits every segment of a bilingual file to IntentoLQA and returns right away with the operation IDs. Use the 'On background review with Intento LQA finished' event, then 'Download background review results'.")]
    public async Task<ReviewFileWithIntentoLqaBackgroundResponse> ReviewFileWithIntentoLqaBackground(
        [ActionParameter] ReviewFileWithIntentoLqaBackgroundRequest input)
    {
        if (input.File == null)
            throw new PluginMisconfigurationException("File is required.");

        using var stream = await fileManagement.DownloadAsync(input.File);
        var content = LoadTransformation(stream, input.File);
        var (sourceLanguage, targetLanguage) = ResolveLanguages(content, input.SourceLanguage, input.TargetLanguage);

        var records = IntentoLqaApiFileProcessor.BuildRecords(
            content, sourceLanguage, targetLanguage, input.StateQualifiers);
        if (records.Count == 0)
            throw new PluginApplicationException("No reviewable segments were found in the file.");

        var operationIds = await SubmitRecords(records, input.WorkflowId);

        StoreBackgroundState(content, new IntentoLqaApiBackgroundStateDto
        {
            WorkflowId = string.IsNullOrWhiteSpace(input.WorkflowId) ? null : input.WorkflowId.Trim(),
            SourceLanguage = sourceLanguage,
            TargetLanguage = targetLanguage,
            Operations = records
                .Select(x => new IntentoLqaApiOperationMappingDto
                {
                    OperationId = x.OperationId,
                    UnitIndex = x.UnitIndex,
                    SegmentIndex = x.SegmentIndex
                })
                .ToList()
        });

        var transformationFile = await fileManagement.UploadAsync(
            content.ToStream(),
            MediaTypes.Xliff2,
            content.BilingualFileName);

        return new ReviewFileWithIntentoLqaBackgroundResponse
        {
            File = transformationFile,
            OperationIds = operationIds.Distinct().ToList(),
            SourceLanguage = sourceLanguage,
            TargetLanguage = targetLanguage,
            TotalSegmentsSentForReview = records.Count
        };
    }

    [Action("Download background review results",
        Description = "Downloads the results of a background IntentoLQA review and writes them back to the transformation file. Run it after the review has finished.")]
    public async Task<QualityEstimationResponse> DownloadBackgroundIntentoReview(
        [ActionParameter] DownloadBackgroundIntentoReviewRequest input)
    {
        if (input.File == null)
            throw new PluginMisconfigurationException("Transformation file is required.");

        var thresholds = IntentoLqaApiFileProcessor.ResolveThresholds(input.ScoreThreshold, input.TextScoreThreshold);

        using var stream = await fileManagement.DownloadAsync(input.File);
        var content = LoadTransformation(stream, input.File);
        var state = GetBackgroundState(content)
            ?? throw new PluginMisconfigurationException(
                "The transformation file has no IntentoLQA background metadata. Use the file returned by 'Review in background with Intento LQA'.");

        var records = IntentoLqaApiFileProcessor.BuildRecords(content, state.SourceLanguage, state.TargetLanguage);
        AssignOperations(records, state);

        var recordsToEvaluate = records.Where(x => !string.IsNullOrWhiteSpace(x.OperationId)).ToList();
        var mappedOperationIds = recordsToEvaluate.Select(x => x.OperationId).Distinct().ToList();

        var results = await IntentoLqaApiService.CheckOperationsAsync(Client, mappedOperationIds);
        var stillRunning = mappedOperationIds.Count(x => !results.ContainsKey(x));
        if (stillRunning > 0)
            throw new PluginApplicationException(
                $"{stillRunning} of {mappedOperationIds.Count} IntentoLQA operations are still running. Wait for the 'On background review with Intento LQA finished' event before downloading the results.");

        var summary = IntentoLqaApiFileProcessor.Apply(
            recordsToEvaluate,
            results,
            thresholds,
            input.AddScoreToSegmentComment ?? true,
            input.AddErrorComments ?? true);

        return await BuildResponse(content, input.File.Name, input.OutputFileHandling, summary);
    }

    private async Task<IReadOnlyList<string>> SubmitRecords(
        List<IntentoLqaApiSegmentRecord> records,
        string? workflowId)
    {
        var items = records
            .Select(x => new IntentoLqaApiItem(x.SourceText, x.TargetText, x.SourceLanguage, x.TargetLanguage))
            .ToList();

        var operationIds = await IntentoLqaApiService.SubmitManyAsync(Client, items, workflowId);

        for (var i = 0; i < records.Count; i++)
            records[i].OperationId = operationIds[i];

        return operationIds;
    }

    private async Task<QualityEstimationResponse> BuildResponse(
        Transformation content,
        string fileName,
        string? outputFileHandling,
        IntentoLqaApiSummary summary)
    {
        var handling = string.Equals(outputFileHandling, "xliff1", StringComparison.OrdinalIgnoreCase)
            ? "xliff1"
            : null;

        var file = await OutputFileHandler.ToOutputFile(fileManagement, content, handling, fileName);

        return new QualityEstimationResponse
        {
            File = file,
            TotalSegmentsProcessed = summary.Processed,
            TotalSegmentsFinalized = summary.Finalized,
            TotalSegmentsUnderThreshhold = summary.UnderThreshold,
            AverageMetric = summary.NumericScoreCount > 0
                ? (float)(summary.TotalScore / summary.NumericScoreCount)
                : 0f,
            PercentageSegmentsUnderThreshhold = summary.Processed > 0
                ? (float)summary.UnderThreshold / summary.Processed
                : 0f
        };
    }

    private static (string Source, string Target) ResolveLanguages(
        Transformation content,
        string? sourceInput,
        string? targetInput)
    {
        var source = IntentoLqaApiFileProcessor.ResolveRequiredLanguage(
            sourceInput, content.SourceLanguage, null,
            "Source language is not defined. Provide Source language.");
        var target = IntentoLqaApiFileProcessor.ResolveRequiredLanguage(
            targetInput, content.TargetLanguage, null,
            "Target language is not defined. Provide Target language.");

        return (source, target);
    }

    private static void AssignOperations(List<IntentoLqaApiSegmentRecord> records, IntentoLqaApiBackgroundStateDto state)
    {
        var operationByPosition = state.Operations
            .Where(x => !string.IsNullOrWhiteSpace(x.OperationId))
            .ToDictionary(x => (x.UnitIndex, x.SegmentIndex), x => x.OperationId);

        foreach (var record in records)
        {
            if (operationByPosition.TryGetValue((record.UnitIndex, record.SegmentIndex), out var operationId))
                record.OperationId = operationId;
        }

        var mapped = records.Count(x => !string.IsNullOrWhiteSpace(x.OperationId));
        if (mapped != operationByPosition.Count)
            throw new PluginApplicationException(
                "Some submitted segments could not be mapped back to the file. Make sure the file was not changed after the background review started.");
    }

    private static IntentoLqaApiBackgroundStateDto? GetBackgroundState(Transformation content)
    {
        var metadata = content.MetaData.Find(x =>
            x.Category.Contains(TransformationIntentoMetadata.Category)
            && x.Type == TransformationIntentoMetadata.IntentoLqaApiBackgroundStateType);

        if (metadata == null || string.IsNullOrWhiteSpace(metadata.Value))
            return null;

        return JsonConvert.DeserializeObject<IntentoLqaApiBackgroundStateDto>(metadata.Value);
    }

    private static void StoreBackgroundState(Transformation content, IntentoLqaApiBackgroundStateDto state)
    {
        var existing = content.MetaData
            .Where(x => x.Category.Contains(TransformationIntentoMetadata.Category)
                        && x.Type == TransformationIntentoMetadata.IntentoLqaApiBackgroundStateType)
            .ToList();

        foreach (var metadata in existing)
            content.MetaData.Remove(metadata);

        content.MetaData.Add(new(
            TransformationIntentoMetadata.IntentoLqaApiBackgroundStateType,
            JsonConvert.SerializeObject(state))
        {
            Category = [TransformationIntentoMetadata.Category]
        });
    }
}
