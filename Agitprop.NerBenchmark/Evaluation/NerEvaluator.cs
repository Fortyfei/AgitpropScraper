using Agitprop.NerBenchmark.Corpus;

namespace Agitprop.NerBenchmark.Evaluation;

public readonly record struct PredictedSpan(int Start, int End, string Type);

public sealed record MetricResult(int TruePositives, int FalsePositives, int FalseNegatives)
{
    public static MetricResult Empty { get; } = new(0, 0, 0);

    /// <summary>No predictions and nothing to find counts as a perfect score.</summary>
    public double Precision => Divide(TruePositives, TruePositives + FalsePositives);

    public double Recall => Divide(TruePositives, TruePositives + FalseNegatives);

    public double F1 => Precision + Recall == 0
        ? 0
        : 2 * Precision * Recall / (Precision + Recall);

    public MetricResult Add(MetricResult other) => new(
        TruePositives + other.TruePositives,
        FalsePositives + other.FalsePositives,
        FalseNegatives + other.FalseNegatives);

    private static double Divide(int numerator, int denominator) =>
        denominator == 0 ? 1 : (double)numerator / denominator;
}

public enum EntityErrorCategory
{
    /// <summary>Same type, overlapping span, different boundary.</summary>
    Boundary,

    /// <summary>Identical boundary, different type.</summary>
    Type,

    /// <summary>Annotated entity with no overlapping prediction.</summary>
    Missed,

    /// <summary>Prediction with no overlapping annotation.</summary>
    Spurious
}

public sealed record EntityError(
    EntityErrorCategory Category,
    string ArticleId,
    CorpusAnnotation? Gold,
    string? GoldText,
    PredictedSpan? Predicted,
    string? PredictedText);

public sealed record ArticleEvaluation(
    string ArticleId,
    string Source,
    string Split,
    IReadOnlyList<CorpusAnnotation> Gold,
    IReadOnlyList<PredictedSpan> Predicted,
    MetricResult Metrics,
    IReadOnlyList<EntityError> Errors);

public static class NerEvaluator
{
    /// <summary>Exact (start, end, type) matching; a duplicate prediction is a false positive.</summary>
    public static MetricResult Score(
        IReadOnlyList<CorpusAnnotation> gold,
        IReadOnlyList<PredictedSpan> predicted)
    {
        var remainingGold = gold.ToList();
        var truePositives = 0;
        var falsePositives = 0;

        foreach (var prediction in predicted)
        {
            var index = remainingGold.FindIndex(candidate =>
                candidate.Start == prediction.Start
                && candidate.End == prediction.End
                && string.Equals(candidate.Type, prediction.Type, StringComparison.Ordinal));
            if (index >= 0)
            {
                truePositives++;
                remainingGold.RemoveAt(index);
            }
            else
            {
                falsePositives++;
            }
        }

        return new MetricResult(truePositives, falsePositives, remainingGold.Count);
    }

    /// <summary>
    /// Scores an article and classifies every remaining span exactly once: same type with a
    /// different boundary, identical boundary with a different type, missed or spurious.
    /// </summary>
    public static ArticleEvaluation Evaluate(CorpusArticle article, IReadOnlyList<PredictedSpan> predicted)
    {
        var remainingGold = article.Entities.OrderBy(entity => entity.Start).ThenBy(entity => entity.End).ToList();
        var unmatchedPredictions = predicted.OrderBy(span => span.Start).ThenBy(span => span.End).ToList();
        var truePositives = 0;

        foreach (var prediction in unmatchedPredictions.ToList())
        {
            var index = remainingGold.FindIndex(gold =>
                gold.Start == prediction.Start
                && gold.End == prediction.End
                && string.Equals(gold.Type, prediction.Type, StringComparison.Ordinal));
            if (index >= 0)
            {
                truePositives++;
                remainingGold.RemoveAt(index);
                unmatchedPredictions.Remove(prediction);
            }
        }

        var errors = new List<EntityError>();
        var falsePositiveCount = unmatchedPredictions.Count;
        var falseNegativeCount = remainingGold.Count;

        for (var index = 0; index < unmatchedPredictions.Count;)
        {
            var prediction = unmatchedPredictions[index];
            var goldIndex = remainingGold.FindIndex(gold =>
                string.Equals(gold.Type, prediction.Type, StringComparison.Ordinal)
                && gold.Start < prediction.End
                && prediction.Start < gold.End);
            if (goldIndex >= 0)
            {
                errors.Add(CreateError(EntityErrorCategory.Boundary, article, remainingGold[goldIndex], prediction));
                remainingGold.RemoveAt(goldIndex);
                unmatchedPredictions.RemoveAt(index);
                continue;
            }

            index++;
        }

        for (var index = 0; index < unmatchedPredictions.Count;)
        {
            var prediction = unmatchedPredictions[index];
            var goldIndex = remainingGold.FindIndex(gold =>
                gold.Start == prediction.Start && gold.End == prediction.End);
            if (goldIndex >= 0)
            {
                errors.Add(CreateError(EntityErrorCategory.Type, article, remainingGold[goldIndex], prediction));
                remainingGold.RemoveAt(goldIndex);
                unmatchedPredictions.RemoveAt(index);
                continue;
            }

            index++;
        }

        errors.AddRange(remainingGold.Select(gold =>
            CreateError(EntityErrorCategory.Missed, article, gold, null)));
        errors.AddRange(unmatchedPredictions.Select(prediction =>
            CreateError(EntityErrorCategory.Spurious, article, null, prediction)));

        return new ArticleEvaluation(
            article.Id,
            article.Source,
            article.Split,
            article.Entities,
            predicted,
            new MetricResult(truePositives, falsePositiveCount, falseNegativeCount),
            errors);
    }

    public static MetricResult Aggregate(IEnumerable<ArticleEvaluation> evaluations) =>
        evaluations.Aggregate(MetricResult.Empty, (total, evaluation) => total.Add(evaluation.Metrics));

    private static EntityError CreateError(
        EntityErrorCategory category,
        CorpusArticle article,
        CorpusAnnotation? gold,
        PredictedSpan? predicted) =>
        new(
            category,
            article.Id,
            gold,
            gold is null ? null : article.Text[gold.Start..gold.End],
            predicted,
            predicted is null ? null : article.Text[predicted.Value.Start..predicted.Value.End]);
}
