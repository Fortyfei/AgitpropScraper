using Agitprop.NerBenchmark.Corpus;

namespace Agitprop.UnitTests;

public class NerCorpusTests
{
    [Test]
    public void FromMarkup_ProducesOffsetsOverThePlainText()
    {
        var article = CorpusFile.FromMarkup(
            "telex-1", "telex", "dev", "[[Kovács Béla|PER]] és [[Tisza|LOC]] találkozott.");

        Assert.Multiple(() =>
        {
            Assert.That(article.Text, Is.EqualTo("Kovács Béla és Tisza találkozott."));
            Assert.That(article.Entities.Select(entity => (entity.Start, entity.End, entity.Type)),
                Is.EqualTo(new[]
                {
                    (0, 11, "PER"),
                    (15, 20, "LOC")
                }));
        });
    }

    [Test]
    public void MarkupRoundTrip_IsLossless()
    {
        const string markup = "[[Kovács Béla|PER]] és [[Tisza|LOC]] találkozott [[Tiszán|LOC]].";
        var article = CorpusFile.FromMarkup("telex-1", "telex", "dev", markup);

        Assert.That(CorpusFile.ToMarkup(article), Is.EqualTo(markup));
    }

    [Test]
    public void Markup_KeepsCanonicalIdentityAndRoundTrips()
    {
        const string markup =
            "[[Magyarországon|LOC|Magyarország|LOC]] és [[Putyin|PER|Vlagyimir Putyin|PER]] "
            + "meg [[Balog Kevin|PER|!new]].";

        var article = CorpusFile.FromMarkup("telex-1", "telex", "dev", markup);

        Assert.Multiple(() =>
        {
            Assert.That(article.Entities.Select(entity => entity.CanonicalId),
                Is.EqualTo(new[] { "Magyarország|LOC", "Vlagyimir Putyin|PER", "!new" }));
            Assert.That(CorpusFile.ToMarkup(article), Is.EqualTo(markup));
            Assert.That(article.Text, Does.Not.Contain("|"));
        });
    }

    [Test]
    public void Markup_RejectsEmptyCanonicalId()
    {
        Assert.That(
            () => CorpusFile.FromMarkup("a", "s", "dev", "[[Putyin|PER|]]"),
            Throws.TypeOf<CorpusValidationException>());
    }

    [Test]
    public void FromMarkup_RejectsMissingTypeAndUnclosedSpan()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                () => CorpusFile.FromMarkup("a", "s", "dev", "[[Putyin]]"),
                Throws.TypeOf<CorpusValidationException>());
            Assert.That(
                () => CorpusFile.FromMarkup("a", "s", "dev", "[[Putyin|PER"),
                Throws.TypeOf<CorpusValidationException>());
        });
    }

    [Test]
    public void Validate_RejectsOverlappingAnnotations()
    {
        var article = CorpusFile.FromMarkup(
            "a", "s", "dev", "[[Putyin|PER]] beszélt.");
        article.Entities.Add(new CorpusAnnotation { Start = 2, End = 5, Type = "PER" });

        Assert.That(() => CorpusFile.Validate(Document(article)), Throws.TypeOf<CorpusValidationException>());
    }

    [Test]
    public void Validate_AllowsAdjacentAnnotations()
    {
        var article = CorpusFile.FromMarkup(
            "a", "s", "dev", "[[Putyin|PER]][[Orbán|PER]]");

        Assert.That(() => CorpusFile.Validate(Document(article)), Throws.Nothing);
    }

    [Test]
    public void Validate_RejectsUnsupportedEntityType()
    {
        var article = ArticleWithAnnotation(0, 6, "XXX");

        Assert.That(
            () => CorpusFile.Validate(Document(article)),
            Throws.TypeOf<CorpusValidationException>().With.Message.Contains("unsupported entity type"));
    }

    [Test]
    public void Validate_RejectsOutOfRangeAnnotation()
    {
        var article = ArticleWithAnnotation(50, 56, "PER");

        Assert.That(
            () => CorpusFile.Validate(Document(article)),
            Throws.TypeOf<CorpusValidationException>().With.Message.Contains("out-of-range"));
    }

    [Test]
    public void Validate_RejectsAnnotationWithSurroundingWhitespace()
    {
        var article = ArticleWithAnnotation(0, 7, "PER");

        Assert.That(
            () => CorpusFile.Validate(Document(article)),
            Throws.TypeOf<CorpusValidationException>().With.Message.Contains("surrounding whitespace"));
    }

    [Test]
    public void Validate_RejectsDuplicateArticleIds()
    {
        var first = CorpusFile.FromMarkup("a", "s", "dev", "Putyin");
        var second = CorpusFile.FromMarkup("a", "s", "test", "Orbán");

        Assert.That(() => CorpusFile.Validate(Document(first, second)),
            Throws.TypeOf<CorpusValidationException>().With.Message.Contains("unique"));
    }

    [Test]
    public void Read_RejectsUnknownSchema()
    {
        const string json = """
            { "schema": "other/1", "corpusVersion": "v1", "createdOn": "2026-12-03",
              "articles": [ { "id": "a", "source": "s", "split": "dev", "text": "x" } ] }
            """;

        Assert.That(() => CorpusFile.Read(json, "test"),
            Throws.TypeOf<CorpusValidationException>().With.Message.Contains("unsupported schema"));
    }

    private static CorpusDocument Document(params CorpusArticle[] articles) => new()
    {
        CorpusVersion = "test-v1",
        CreatedOn = "2026-12-03",
        Articles = articles.ToList()
    };

    private static CorpusArticle ArticleWithAnnotation(int start, int end, string type)
    {
        var article = new CorpusArticle
        {
            Id = "a",
            Source = "s",
            Split = "dev",
            Text = "Putyin beszélt."
        };
        article.Entities.Add(new CorpusAnnotation { Start = start, End = end, Type = type });
        return article;
    }
}
