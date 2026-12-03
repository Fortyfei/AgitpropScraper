using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agitprop.NerBenchmark.Evaluation;

public static class ResolutionReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void WriteJson(ResolutionReport report, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(report, JsonOptions));

    public static void WriteMarkdown(ResolutionReport report, string path) =>
        File.WriteAllText(path, RenderMarkdown(report));

    public static string RenderMarkdown(ResolutionReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# Entity resolution: {report.CorpusVersion} / {report.Split} ({report.Mode})");
        builder.AppendLine();
        builder.AppendLine($"- Corpus: `{Path.GetFileName(report.CorpusPath)}`");
        builder.AppendLine($"- Catalog entities: {report.CatalogEntities}");
        builder.AppendLine(
            $"- Labeled mentions: {report.LabeledMentions} of {report.TotalMentions} "
            + $"(coverage {report.Coverage:0.0%})");
        builder.AppendLine($"- Accuracy: {report.Accuracy:0.000} ({report.Correct}/{report.LabeledMentions})");
        builder.AppendLine();

        builder.AppendLine("## Outcomes");
        builder.AppendLine();
        builder.AppendLine("| Outcome | Count |");
        builder.AppendLine("|---|---:|");
        foreach (var outcome in Enum.GetValues<ResolutionOutcome>())
        {
            builder.AppendLine(
                $"| {outcome} | {report.Results.Count(result => result.Outcome == outcome)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## By expectation kind");
        builder.AppendLine();
        builder.AppendLine("| Expectation | Mentions | Correct | Accuracy |");
        builder.AppendLine("|---|---:|---:|---:|");
        foreach (var group in report.Results
            .GroupBy(result => DescribeExpectation(result.Expectation))
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var correct = group.Count(result => result.Outcome == ResolutionOutcome.Correct);
            builder.AppendLine(
                $"| {group.Key} | {group.Count()} | {correct} | "
                + $"{(group.Count() == 0 ? 0 : (double)correct / group.Count()):0.000} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Resolution flags");
        builder.AppendLine();
        builder.AppendLine("| Flag | Mentions |");
        builder.AppendLine("|---|---:|");
        builder.AppendLine($"| Type conflict (entity type differs from the mention type) | {report.Results.Count(result => result.TypeConflict)} |");
        builder.AppendLine($"| Ambiguous alias (several candidates) | {report.Results.Count(result => result.AliasAmbiguous)} |");
        builder.AppendLine($"| Created a new entity | {report.Results.Count(result => result.Actual == Corpus.CorpusAnnotation.NewEntity)} |");
        builder.AppendLine($"| Rejected | {report.Results.Count(result => result.Actual == Corpus.CorpusAnnotation.RejectedEntity)} |");

        builder.AppendLine();
        builder.AppendLine("## Mismatches");
        builder.AppendLine();
        var mismatches = report.Results
            .Where(result => result.Outcome != ResolutionOutcome.Correct)
            .OrderBy(result => result.ArticleId, StringComparer.Ordinal)
            .ToList();
        if (mismatches.Count == 0)
        {
            builder.AppendLine("None.");
        }
        else
        {
            builder.AppendLine("| Article | Surface | Type | Expected | Actual | Outcome | Type conflict | Ambiguous |");
            builder.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var result in mismatches)
            {
                builder.AppendLine(
                    $"| {result.ArticleId} | {result.Surface} | {result.Type} "
                    + $"| {result.Expectation} | {result.Actual} | {result.Outcome} "
                    + $"| {result.TypeConflict} | {result.AliasAmbiguous} |");
            }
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
        builder.AppendLine("## Reproduce");
        builder.AppendLine();
        builder.AppendLine("```");
        builder.AppendLine("dotnet run --project Agitprop.NerBenchmark -- evaluate-resolution \\");
        builder.AppendLine($"  --corpus <corpus.json> --split {report.Split} --mode {report.Mode} \\");
        builder.AppendLine("  --output <report-dir>");
        builder.AppendLine("```");

        return builder.ToString();
    }

    private static string DescribeExpectation(string expectation) => expectation switch
    {
        Corpus.CorpusAnnotation.NewEntity => "new entity",
        Corpus.CorpusAnnotation.RejectedEntity => "rejected",
        _ => "existing catalog entity"
    };

    internal static string Format(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
}
