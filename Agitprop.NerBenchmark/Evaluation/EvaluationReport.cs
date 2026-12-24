using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Agitprop.NerBenchmark.Corpus;
using Agitprop.Scraper.NLPService;

namespace Agitprop.NerBenchmark.Evaluation;

public sealed record GroupMetric(string Key, int Articles, int GoldCount, int PredictedCount, MetricResult Metrics);

public sealed record EvaluationReport(
    string CorpusPath,
    string CorpusVersion,
    string CorpusSha256,
    string CorpusCreatedOn,
    string Split,
    string ModelDirectory,
    string? ModelSha256,
    int WindowTokens,
    int WindowOverlapTokens,
    double TotalMilliseconds,
    double MeanArticleMilliseconds,
    string ToolVersion,
    string RuntimeVersion,
    DateTimeOffset EvaluatedAt,
    int ArticleCount,
    int GoldCount,
    int PredictedCount,
    MetricResult Metrics,
    IReadOnlyList<GroupMetric> ByType,
    IReadOnlyList<GroupMetric> BySource,
    IReadOnlyList<ArticleEvaluation> Articles,
    IReadOnlyList<EntityError> Errors,
    IReadOnlyList<string> Warnings)
{
    public string? ModelSource { get; init; }
    public string? ModelRevision { get; init; }
    public CorpusProvenance? SourceProvenance { get; init; }
    public bool HasModelManifest { get; init; }
}

public static class EvaluationReportBuilder
{
    /// <summary>Groups with fewer gold entities than this only get a warning, not a conclusion.</summary>
    public const int SmallSampleThreshold = 20;

    /// <summary>Evaluations with fewer articles than this only get a small-sample warning at the corpus level.</summary>
    public const int SmallArticleSampleThreshold = 20;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static EvaluationReport Build(
        CorpusDocument document,
        string corpusPath,
        IReadOnlyList<ArticleEvaluation> evaluations,
        string split,
        string modelDirectory,
        string? modelSha256,
        int windowTokens,
        int windowOverlapTokens,
        double totalMilliseconds,
        string toolVersion,
        string runtimeVersion,
        DateTimeOffset evaluatedAt,
        string? modelSource = null,
        string? modelRevision = null)
    {
        var warnings = new List<string>();

        var byType = CorpusSchema.EntityTypes
            .Select(type => CreateGroup(
                type,
                evaluations,
                gold => gold.Type == type,
                predicted => predicted.Type == type))
            .ToList();

        var bySource = evaluations
            .GroupBy(evaluation => evaluation.Source, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => CreateGroup(group.Key, group.ToList(), _ => true, _ => true))
            .ToList();

        AddSmallSampleWarnings(warnings, byType, "type");
        AddSmallSampleWarnings(warnings, bySource, "source");

        if (byType.Any(group => group.GoldCount == 0))
        {
            warnings.Add("At least one entity type has no annotated gold spans; its metrics are not meaningful yet.");
        }

        var unassigned = document.Articles.Count(article => article.Split == "unassigned");
        if (unassigned > 0 && split == "all")
        {
            warnings.Add($"{unassigned} article(s) have split 'unassigned' and were excluded from the run.");
        }

        if (evaluations.Count < SmallArticleSampleThreshold)
        {
            warnings.Add(
                $"This evaluation includes only {evaluations.Count} article(s) (threshold {SmallArticleSampleThreshold}); "
                + "treat its corpus-level metrics as indicative.");
        }

        return new EvaluationReport(
            corpusPath,
            document.CorpusVersion,
            CorpusFile.ComputeSha256(corpusPath),
            document.CreatedOn,
            split,
            modelDirectory,
            modelSha256,
            windowTokens,
            windowOverlapTokens,
            totalMilliseconds,
            evaluations.Count == 0 ? 0 : totalMilliseconds / evaluations.Count,
            toolVersion,
            runtimeVersion,
            evaluatedAt,
            evaluations.Count,
            evaluations.Sum(evaluation => evaluation.Gold.Count),
            evaluations.Sum(evaluation => evaluation.Predicted.Count),
            NerEvaluator.Aggregate(evaluations),
            byType,
            bySource,
            evaluations,
            evaluations.SelectMany(evaluation => evaluation.Errors).ToList(),
            warnings)
        {
            ModelSource = modelSource
                ?? (string.Equals(modelSha256, NerModelIdentity.ModelSha256, StringComparison.OrdinalIgnoreCase)
                    ? NerModelIdentity.Repository
                    : null),
            ModelRevision = modelRevision
                ?? (string.Equals(modelSha256, NerModelIdentity.ModelSha256, StringComparison.OrdinalIgnoreCase)
                    ? NerModelIdentity.Revision
                    : null),
            HasModelManifest = modelSource is not null || modelRevision is not null,
            SourceProvenance = document.Provenance
        };
    }

    public static void WriteJson(EvaluationReport report, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(report, JsonOptions));

    public static void WriteMarkdown(EvaluationReport report, string path) =>
        File.WriteAllText(path, RenderMarkdown(report));

    public static string RenderMarkdown(EvaluationReport report)
    {
        var builder = new StringBuilder();

        builder.AppendLine($"# NER evaluation: {report.CorpusVersion} / {report.Split}");
        builder.AppendLine();
        builder.AppendLine($"- Corpus: `{Path.GetFileName(report.CorpusPath)}` (sha256 `{report.CorpusSha256}`)");
        builder.AppendLine($"- Corpus created: {report.CorpusCreatedOn}");
        builder.AppendLine($"- Split: {report.Split}");
        builder.AppendLine($"- Model directory: `{report.ModelDirectory}`");
        builder.AppendLine($"- Model source: `{report.ModelSource ?? "custom/unknown"}`");
        builder.AppendLine($"- Model sha256: `{report.ModelSha256 ?? "not hashed"}`");
        builder.AppendLine($"- Model revision: `{report.ModelRevision ?? "custom/unknown"}`");
        if (report.SourceProvenance is { } provenance)
        {
            builder.AppendLine(
                $"- Benchmark source: [{provenance.Source}]({provenance.SourceUrl}) at `{provenance.Revision}`");
            builder.AppendLine(
                $"- Source split: `{provenance.Split}`; license: `{provenance.License}`; "
                + $"SHA-256: `{provenance.SourceSha256}` ({provenance.FileCount} files)");
            if (!string.IsNullOrWhiteSpace(provenance.ArchiveSha256))
            {
                builder.AppendLine($"- Archive SHA-256: `{provenance.ArchiveSha256}`");
            }
            if (!string.IsNullOrWhiteSpace(provenance.LicenseFile))
            {
                var licenseHash = string.IsNullOrWhiteSpace(provenance.LicenseSha256)
                    ? string.Empty
                    : $" (sha256 `{provenance.LicenseSha256}`)";
                builder.AppendLine($"- License file: `{provenance.LicenseFile}`{licenseHash}");
            }
            if (!string.IsNullOrWhiteSpace(provenance.Citation))
            {
                builder.AppendLine($"- Citation: {provenance.Citation}");
            }
            if (!string.IsNullOrWhiteSpace(provenance.Limitations))
            {
                builder.AppendLine($"- Limitations: {provenance.Limitations}");
            }
            if (!string.IsNullOrWhiteSpace(provenance.LicenseText))
            {
                builder.AppendLine();
                builder.AppendLine("## Required source license notice");
                builder.AppendLine(provenance.LicenseText.TrimEnd());
                builder.AppendLine();
            }
        }

        builder.AppendLine($"- Window: {report.WindowTokens} tokens, overlap {report.WindowOverlapTokens}");
        builder.AppendLine(
            $"- Inference: {report.TotalMilliseconds:0} ms total, "
            + $"{report.MeanArticleMilliseconds:0} ms per article");
        builder.AppendLine($"- Tool: {report.ToolVersion}; runtime {report.RuntimeVersion}");
        builder.AppendLine($"- Run: {report.EvaluatedAt:O}");
        builder.AppendLine();

        builder.AppendLine("## Summary");
        builder.AppendLine();
        builder.AppendLine(
            $"Articles: {report.ArticleCount}, annotated entities: {report.GoldCount}, "
            + $"predicted entities: {report.PredictedCount}");
        builder.AppendLine();
        AppendMetricTable(builder,
            [new GroupMetric("all", report.ArticleCount, report.GoldCount, report.PredictedCount, report.Metrics)]);

        builder.AppendLine("## By entity type");
        builder.AppendLine();
        AppendMetricTable(builder, report.ByType);

        builder.AppendLine("## By source");
        builder.AppendLine();
        AppendMetricTable(builder, report.BySource);

        builder.AppendLine("## Errors");
        builder.AppendLine();
        builder.AppendLine("| Category | Count |");
        builder.AppendLine("|---|---:|");
        foreach (var category in Enum.GetValues<EntityErrorCategory>())
        {
            builder.AppendLine($"| {category} | {report.Errors.Count(error => error.Category == category)} |");
        }

        builder.AppendLine();
        foreach (var group in report.Errors.GroupBy(error => error.Category).OrderBy(group => group.Key))
        {
            builder.AppendLine($"### {group.Key} (first 5)");
            builder.AppendLine();
            builder.AppendLine("| Article | Gold | Predicted |");
            builder.AppendLine("|---|---|---|");
            foreach (var error in group.Take(5))
            {
                builder.AppendLine(
                    $"| {error.ArticleId} | {Describe(error.Gold, error.GoldText)} "
                    + $"| {DescribePredicted(error.Predicted, error.PredictedText)} |");
            }

            builder.AppendLine();
        }

        builder.AppendLine("## Articles");
        builder.AppendLine();
        builder.AppendLine("| Article | Source | Split | Gold | Predicted | TP | FP | FN | Precision | Recall | F1 |");
        builder.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var article in report.Articles.OrderBy(article => article.ArticleId, StringComparer.Ordinal))
        {
            builder.AppendLine(
                $"| {article.ArticleId} | {article.Source} | {article.Split} "
                + $"| {article.Gold.Count} | {article.Predicted.Count} "
                + $"| {article.Metrics.TruePositives} | {article.Metrics.FalsePositives} "
                + $"| {article.Metrics.FalseNegatives} "
                + $"| {Format(article.Metrics.Precision)} | {Format(article.Metrics.Recall)} "
                + $"| {Format(article.Metrics.F1)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Warnings");
        builder.AppendLine();
        if (report.Warnings.Count == 0)
        {
            builder.AppendLine("None.");
        }
        else
        {
            foreach (var warning in report.Warnings)
            {
                builder.AppendLine($"- {warning}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Reproduction");
        builder.AppendLine();
        builder.AppendLine("Same corpus hash, split, model directory and tool version must be used:");
        builder.AppendLine();
        builder.AppendLine("```");
        builder.AppendLine("dotnet run --project Agitprop.NerBenchmark -- evaluate \\");
        builder.AppendLine("  --corpus <corpus.json> --split " + report.Split + " \\");
        builder.AppendLine("  --model-directory <model-dir>"
            + (report.HasModelManifest ? " --manifest <model-manifest.json>" : string.Empty)
            + " --output <report-dir>");
        builder.AppendLine("```");

        return builder.ToString();
    }

    private static GroupMetric CreateGroup(
        string key,
        IReadOnlyList<ArticleEvaluation> evaluations,
        Func<CorpusAnnotation, bool> goldFilter,
        Func<PredictedSpan, bool> predictedFilter)
    {
        var metrics = MetricResult.Empty;
        var goldCount = 0;
        var predictedCount = 0;

        foreach (var evaluation in evaluations)
        {
            var gold = evaluation.Gold.Where(goldFilter).ToList();
            var predicted = evaluation.Predicted.Where(predictedFilter).ToList();
            goldCount += gold.Count;
            predictedCount += predicted.Count;
            metrics = metrics.Add(NerEvaluator.Score(gold, predicted));
        }

        return new GroupMetric(key, evaluations.Count, goldCount, predictedCount, metrics);
    }

    private static void AddSmallSampleWarnings(
        List<string> warnings,
        IReadOnlyList<GroupMetric> groups,
        string dimension)
    {
        foreach (var group in groups.Where(group => group.GoldCount is > 0 and < SmallSampleThreshold))
        {
            warnings.Add(
                $"{dimension} '{group.Key}' has only {group.GoldCount} gold spans "
                + $"(threshold {SmallSampleThreshold}); treat its metrics as indicative.");
        }
    }

    private static void AppendMetricTable(StringBuilder builder, IReadOnlyList<GroupMetric> groups)
    {
        builder.AppendLine("| Group | Articles | Gold | Predicted | TP | FP | FN | Precision | Recall | F1 |");
        builder.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var group in groups)
        {
            builder.AppendLine(
                $"| {group.Key} | {group.Articles} | {group.GoldCount} | {group.PredictedCount} "
                + $"| {group.Metrics.TruePositives} | {group.Metrics.FalsePositives} "
                + $"| {group.Metrics.FalseNegatives} | {Format(group.Metrics.Precision)} "
                + $"| {Format(group.Metrics.Recall)} | {Format(group.Metrics.F1)} |");
        }

        builder.AppendLine();
    }

    private static string Describe(CorpusAnnotation? annotation, string? text) =>
        annotation is null ? "—" : $"`{text}` ({annotation.Type})";

    private static string DescribePredicted(PredictedSpan? span, string? text) =>
        span is null ? "—" : $"`{text}` ({span.Value.Type})";

    private static string Format(double value) =>
        value.ToString("0.000", CultureInfo.InvariantCulture);
}
