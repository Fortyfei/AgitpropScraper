using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;

namespace Agitprop.UnitTests;

public class NerEvaluatorTests
{
    [Test]
    public void Score_ExactSpansAreTruePositives()
    {
        var metrics = NerEvaluator.Score(
            [Annotation(0, 6, "PER"), Annotation(10, 15, "LOC")],
            [new PredictedSpan(0, 6, "PER"), new PredictedSpan(10, 15, "LOC")]);

        Assert.Multiple(() =>
        {
            Assert.That(metrics, Is.EqualTo(new MetricResult(2, 0, 0)));
            Assert.That(metrics.Precision, Is.EqualTo(1));
            Assert.That(metrics.Recall, Is.EqualTo(1));
            Assert.That(metrics.F1, Is.EqualTo(1));
        });
    }

    [Test]
    public void Score_EmptyGoldAndPredictionIsPerfect()
    {
        var metrics = NerEvaluator.Score([], []);

        Assert.Multiple(() =>
        {
            Assert.That(metrics.Precision, Is.EqualTo(1));
            Assert.That(metrics.Recall, Is.EqualTo(1));
            Assert.That(metrics.F1, Is.EqualTo(1));
        });
    }

    [Test]
    public void Score_PredictionWithoutGoldHasZeroPrecision()
    {
        var metrics = NerEvaluator.Score([], [new PredictedSpan(0, 6, "PER")]);

        Assert.Multiple(() =>
        {
            Assert.That(metrics, Is.EqualTo(new MetricResult(0, 1, 0)));
            Assert.That(metrics.Precision, Is.Zero);
            Assert.That(metrics.Recall, Is.EqualTo(1));
            Assert.That(metrics.F1, Is.Zero);
        });
    }

    [Test]
    public void Score_DuplicatePredictionIsFalsePositive()
    {
        var metrics = NerEvaluator.Score(
            [Annotation(0, 6, "PER")],
            [new PredictedSpan(0, 6, "PER"), new PredictedSpan(0, 6, "PER")]);

        Assert.That(metrics, Is.EqualTo(new MetricResult(1, 1, 0)));
    }

    [Test]
    public void Evaluate_ShortBoundaryIsBoundaryError()
    {
        var evaluation = NerEvaluator.Evaluate(
            Article("Putyin beszélt.", [Annotation(0, 6, "PER")]),
            [new PredictedSpan(0, 5, "PER")]);

        Assert.Multiple(() =>
        {
            Assert.That(evaluation.Metrics, Is.EqualTo(new MetricResult(0, 1, 1)));
            Assert.That(evaluation.Errors.Single().Category, Is.EqualTo(EntityErrorCategory.Boundary));
            Assert.That(evaluation.Errors.Single().GoldText, Is.EqualTo("Putyin"));
            Assert.That(evaluation.Errors.Single().PredictedText, Is.EqualTo("Putyi"));
        });
    }

    [Test]
    public void Evaluate_WrongTypeIsTypeError()
    {
        var evaluation = NerEvaluator.Evaluate(
            Article("Putyin beszélt.", [Annotation(0, 6, "PER")]),
            [new PredictedSpan(0, 6, "ORG")]);

        Assert.Multiple(() =>
        {
            Assert.That(evaluation.Metrics, Is.EqualTo(new MetricResult(0, 1, 1)));
            Assert.That(evaluation.Errors.Single().Category, Is.EqualTo(EntityErrorCategory.Type));
        });
    }

    [Test]
    public void Evaluate_MissedEntityAndSpuriousPredictionAreSeparateCategories()
    {
        var evaluation = NerEvaluator.Evaluate(
            Article("Putyin beszélt Budapesten.", [Annotation(0, 6, "PER")]),
            [new PredictedSpan(16, 25, "LOC")]);

        Assert.Multiple(() =>
        {
            Assert.That(evaluation.Metrics, Is.EqualTo(new MetricResult(0, 1, 1)));
            Assert.That(
                evaluation.Errors.Select(error => error.Category),
                Is.EquivalentTo(new[] { EntityErrorCategory.Missed, EntityErrorCategory.Spurious }));
        });
    }

    [Test]
    public void Evaluate_AdjacentEntitiesAreScoredIndependently()
    {
        var evaluation = NerEvaluator.Evaluate(
            Article("PutyinOrbán", [Annotation(0, 6, "PER"), Annotation(6, 11, "PER")]),
            [new PredictedSpan(0, 6, "PER"), new PredictedSpan(6, 11, "PER")]);

        Assert.That(evaluation.Metrics, Is.EqualTo(new MetricResult(2, 0, 0)));
    }

    private static CorpusAnnotation Annotation(int start, int end, string type) =>
        new() { Start = start, End = end, Type = type };

    private static CorpusArticle Article(string text, IReadOnlyList<CorpusAnnotation> entities) => new()
    {
        Id = "test-1",
        Source = "test",
        Split = "dev",
        Text = text,
        Entities = entities.ToList()
    };
}
