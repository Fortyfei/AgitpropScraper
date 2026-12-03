using Agitprop.Data;
using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;

namespace Agitprop.UnitTests;

public class ResolutionEvaluatorTests
{
    private static readonly Guid Hungary = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ukraine = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid River = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Party = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly IReadOnlyList<CatalogEntity> Catalog =
    [
        new(Hungary, "Magyarország", "LOC", [new CatalogAlias("Magyarországon")]),
        new(Ukraine, "Ukrajna", "LOC", [new CatalogAlias("Ukrajnában")]),
        new(River, "Tisza", "LOC", []),
        new(Party, "Tisza Párt", "ORG", [new CatalogAlias("Tisza")])
    ];

    [Test]
    public void ResolveCase_InflectedAliasIsCorrect()
    {
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Magyarországon", "LOC", "Magyarország|LOC",
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
            Assert.That(result.Actual, Is.EqualTo("Magyarország|LOC"));
        });
    }

    [Test]
    public void ResolveCase_HomographResolvesByType()
    {
        var index = ResolutionEvaluator.BuildIndex(Catalog);

        var river = ResolutionEvaluator.ResolveCase("a", "Tisza", "LOC", "Tisza|LOC", index);
        var party = ResolutionEvaluator.ResolveCase("a", "Tisza", "ORG", "Tisza Párt|ORG", index);

        Assert.Multiple(() =>
        {
            Assert.That(river.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
            Assert.That(party.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
        });
    }

    [Test]
    public void ResolveCase_CrossTypeDriftIsStillCorrectButFlagged()
    {
        // The NER model often types a country as ORG; one candidate resolves it, but the drift is
        // recorded so the measurement shows how much of the accuracy relies on that fallback.
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Magyarországon", "ORG", "Magyarország|LOC",
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
            Assert.That(result.TypeConflict, Is.True);
        });
    }

    [Test]
    public void ResolveCase_WrongEntityIsWrongLink()
    {
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Ukrajnában", "LOC", "Magyarország|LOC",
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.WrongLink));
    }

    [Test]
    public void ResolveCase_UnknownSurfaceExpectedNewIsCorrect()
    {
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Balog Kevin", "PER", CorpusAnnotation.NewEntity,
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
            Assert.That(result.Actual, Is.EqualTo(CorpusAnnotation.NewEntity));
        });
    }

    [Test]
    public void ResolveCase_KnownEntityExpectedButAnotherEntityCreatedIsMissedEntity()
    {
        // A surface the catalog does not know: the resolver creates a row, which is a miss when the
        // annotator says the mention denotes a catalog entity.
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Kovács Béla", "PER", "Magyarország|LOC",
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.MissedEntity));
    }

    [Test]
    public void ResolveCase_AmbiguousCrossTypeSurfaceIsRejectedAsExpected()
    {
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Tisza", "MISC", CorpusAnnotation.RejectedEntity,
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.Correct));
    }

    [Test]
    public void ResolveCase_UnexpectedRejectionIsFalseRejection()
    {
        var result = ResolutionEvaluator.ResolveCase(
            "a", "Tisza", "MISC", "Tisza|LOC",
            ResolutionEvaluator.BuildIndex(Catalog));

        Assert.That(result.Outcome, Is.EqualTo(ResolutionOutcome.FalseRejection));
    }

    [Test]
    public void EvaluateGold_SkipsUnlabeledMentionsButReportsCoverage()
    {
        var article = CorpusFile.FromMarkup(
            "a", "s", "dev",
            "[[Magyarországon|LOC|Magyarország|LOC]] és [[Putyin|PER]]");
        var document = new CorpusDocument
        {
            CorpusVersion = "test-v1",
            CreatedOn = "2026-12-03",
            Articles = [article]
        };

        var report = ResolutionEvaluator.EvaluateGold(document, [article], "corpus.json", "dev", Catalog);

        Assert.Multiple(() =>
        {
            Assert.That(report.LabeledMentions, Is.EqualTo(1));
            Assert.That(report.TotalMentions, Is.EqualTo(2));
            Assert.That(report.TotalMentions == 0 ? 0 : 1.0 / report.TotalMentions, Is.EqualTo(report.Coverage));
            Assert.That(report.Accuracy, Is.EqualTo(1));
        });
    }
}
