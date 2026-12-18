using Apps.Intento.Constants;
using Apps.Intento.Model.Dto;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Filters.Enums;
using Blackbird.Filters.Extensions;
using Blackbird.Filters.Transformations;
using Newtonsoft.Json.Linq;

namespace Apps.Intento.Utils;

internal static class IntentoLqaApiFileProcessor
{
    private const string ReviewTool = "Intento LQA";
    private const string ScoreNoteCategory = "intento-lqa:score";
    private const string VerdictNoteCategory = "intento-lqa:verdict";
    private const string ErrorNoteSource = "intento-lqa";

    public static List<IntentoLqaApiSegmentRecord> BuildRecords(
        Transformation content,
        string sourceLanguage,
        string targetLanguage,
        IEnumerable<string>? stateQualifiers = null)
    {
        var records = new List<IntentoLqaApiSegmentRecord>();
        var units = content.GetUnits().ToList();
        var qualifierFilter = IntentoLqaEvaluationHelper.NormalizeStateQualifiers(stateQualifiers);

        for (var unitIndex = 0; unitIndex < units.Count; unitIndex++)
        {
            var unit = units[unitIndex];
            for (var segmentIndex = 0; segmentIndex < unit.Segments.Count; segmentIndex++)
            {
                var segment = unit.Segments[segmentIndex];
                if (!ShouldReview(segment, qualifierFilter))
                    continue;

                records.Add(new IntentoLqaApiSegmentRecord
                {
                    Unit = unit,
                    Segment = segment,
                    UnitIndex = unitIndex,
                    SegmentIndex = segmentIndex,
                    SourceText = LineElementMapper.RenderLine(segment.Source),
                    TargetText = LineElementMapper.RenderLine(segment.Target),
                    SourceLanguage = sourceLanguage,
                    TargetLanguage = targetLanguage
                });
            }
        }

        return records;
    }

    public static string ResolveRequiredLanguage(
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

    public static IntentoLqaApiThresholds ResolveThresholds(double? numericThreshold, string? textScoreThreshold)
    {
        var hasNumeric = numericThreshold.HasValue;
        var hasText = !string.IsNullOrWhiteSpace(textScoreThreshold);

        if (hasNumeric == hasText)
            throw new PluginMisconfigurationException(
                "Provide exactly one threshold: either Score threshold or Text verdict threshold.");

        if (hasNumeric)
        {
            if (numericThreshold!.Value < 0 || numericThreshold.Value > 1)
                throw new PluginMisconfigurationException("Score threshold must be in range 0..1.");

            return new(
                IntentoLqaEvaluationHelper.NumericFinalizationMode,
                numericThreshold.Value,
                IntentoLqaEvaluationHelper.DefaultTextScoreThreshold);
        }

        if (!IntentoLqaEvaluationHelper.IsSupportedTextScoreThreshold(textScoreThreshold))
            throw new PluginMisconfigurationException("Text verdict threshold must be one of: low, moderate, risky.");

        return new(
            IntentoLqaEvaluationHelper.TextFinalizationMode,
            0d,
            IntentoLqaEvaluationHelper.NormalizeTextScoreThreshold(textScoreThreshold));
    }

    public static IntentoLqaApiSummary Apply(
        IReadOnlyList<IntentoLqaApiSegmentRecord> records,
        IReadOnlyDictionary<string, IntentoLqaApiResultDto> results,
        IntentoLqaApiThresholds thresholds,
        bool addScoreNote,
        bool addErrorNotes)
    {
        var summary = new IntentoLqaApiSummary();
        var recordedNotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in records)
        {
            if (string.IsNullOrWhiteSpace(record.OperationId) || !results.TryGetValue(record.OperationId, out var result))
                continue;

            var evaluation = IntentoLqaEvaluationHelper.ResolveApiResult(result);
            if (!IntentoLqaEvaluationHelper.IsEvaluationUsableForMode(evaluation, thresholds.FinalizationMode))
                continue;

            summary.Processed++;
            if (evaluation.NormalizedScore.HasValue)
            {
                summary.TotalScore += evaluation.NormalizedScore.Value;
                summary.NumericScoreCount++;
            }

            if (addErrorNotes)
                AddErrorNotes(record.Unit, record.Segment, result.Output?["errors"] as JArray, recordedNotes);

            record.Unit.Provenance.Review.Tool = ReviewTool;
            record.Unit.Quality.ProfileReference = IntentoLqaApiConstants.ProfileReference;

            var numericMode = string.Equals(
                thresholds.FinalizationMode, IntentoLqaEvaluationHelper.NumericFinalizationMode,
                StringComparison.OrdinalIgnoreCase);

            if (numericMode)
            {
                record.Unit.Quality.ScoreThreshold = thresholds.NumericThreshold;
                AddVerdictNote(record.Unit, record.Segment, evaluation.ScoreType, recordedNotes);
            }

            if (evaluation.NormalizedScore.HasValue)
                record.Unit.Quality.Score = (float)evaluation.NormalizedScore.Value;

            if (addScoreNote)
                AddScoreNote(record.Unit, record.Segment, numericMode, evaluation, recordedNotes);

            if (IntentoLqaEvaluationHelper.ShouldFinalize(
                    evaluation, thresholds.FinalizationMode, thresholds.NumericThreshold, thresholds.TextScoreThreshold))
            {
                record.Segment.State = SegmentState.Final;
                summary.Finalized++;
            }
            else
            {
                summary.UnderThreshold++;
            }
        }

        return summary;
    }

    private static bool ShouldReview(Segment segment, IReadOnlySet<string>? stateQualifiers)
    {
        if (segment == null || segment.IsIgnorbale || segment.State == SegmentState.Final)
            return false;

        var stateQualifier = segment.TargetAttributes
            .FirstOrDefault(x => x.Name == "state-qualifier")?
            .Value;
        if (!IntentoLqaEvaluationHelper.MatchesStateQualifier(stateQualifier, stateQualifiers))
            return false;

        return !string.IsNullOrWhiteSpace(LineElementMapper.RenderLine(segment.Source))
               && !string.IsNullOrWhiteSpace(LineElementMapper.RenderLine(segment.Target));
    }

    private static void AddErrorNotes(Unit unit, Segment segment, JArray? errors, HashSet<string> recordedNotes)
    {
        if (errors == null || errors.Count == 0)
            return;

        unit.Notes ??= [];

        foreach (var error in errors.OfType<JObject>())
        {
            var type = error["errorType"]?.ToString() ?? error["error_type"]?.ToString();
            var description = error["description"]?.ToString();
            var severity = error["severity"]?.ToString();

            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(description))
                continue;

            var category = $"{ErrorNoteSource}:{NormalizeCategoryPart(type)}";
            var text = string.IsNullOrWhiteSpace(severity)
                ? description.Trim()
                : $"[{severity.Trim()}] {description.Trim()}";

            if (!recordedNotes.Add($"{unit.Id}|{segment.Id}|{category}|{text}"))
                continue;

            unit.Notes.Add(new Note(text) { Category = category, Reference = segment.Id });
        }
    }

    private static void AddScoreNote(
        Unit unit,
        Segment segment,
        bool numericMode,
        IntentoLqaResolvedEvaluation evaluation,
        HashSet<string> recordedNotes)
    {
        string? text = numericMode
            ? evaluation.NormalizedScore.HasValue
                ? IntentoLqaEvaluationHelper.FormatNumericScoreNote(evaluation.NormalizedScore.Value)
                : null
            : evaluation.ScoreType == null
                ? null
                : IntentoLqaEvaluationHelper.FormatTextScoreNote(evaluation.ScoreType);

        AddNote(unit, segment, ScoreNoteCategory, text, recordedNotes);
    }

    private static void AddVerdictNote(Unit unit, Segment segment, string? scoreType, HashSet<string> recordedNotes)
    {
        if (string.IsNullOrWhiteSpace(scoreType))
            return;

        AddNote(unit, segment, VerdictNoteCategory, IntentoLqaEvaluationHelper.FormatVerdictNote(scoreType), recordedNotes);
    }

    private static void AddNote(Unit unit, Segment segment, string category, string? text, HashSet<string> recordedNotes)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        unit.Notes ??= [];

        if (!recordedNotes.Add($"{unit.Id}|{segment.Id}|{category}|{text}"))
            return;

        unit.Notes.Add(new Note(text) { Category = category, Reference = segment.Id });
    }

    private static string NormalizeCategoryPart(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-");
        return new string(normalized.Where(ch => char.IsLetterOrDigit(ch) || ch == '-').ToArray());
    }
}

internal sealed class IntentoLqaApiSegmentRecord
{
    public required Unit Unit { get; init; }

    public required Segment Segment { get; init; }

    public required int UnitIndex { get; init; }

    public required int SegmentIndex { get; init; }

    public required string SourceText { get; init; }

    public required string TargetText { get; init; }

    public required string SourceLanguage { get; init; }

    public required string TargetLanguage { get; init; }

    public string OperationId { get; set; } = string.Empty;
}

internal sealed record IntentoLqaApiThresholds(
    string FinalizationMode,
    double NumericThreshold,
    string TextScoreThreshold);

internal sealed class IntentoLqaApiSummary
{
    public int Processed { get; set; }

    public int Finalized { get; set; }

    public int UnderThreshold { get; set; }

    public double TotalScore { get; set; }

    public int NumericScoreCount { get; set; }
}
