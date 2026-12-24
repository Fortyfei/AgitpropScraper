using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;
using Agitprop.Scraper.NLPService;

namespace Agitprop.UnitTests;

public class NerKorCorpusImporterTests
{
    private const string Header =
        "# global.columns = FORM LEMMA UPOS XPOS FEATS CONLL:NER EMMORPH:LEMMA\n";

    [Test]
    public void Import_ConvertsIob2ToExactOffsetsAndRecordsProvenance()
    {
        var source = Header
            + Row("Kov\u00e1cs", "B-PER") + "\n"
            + Row("B\u00e9la", "I-PER") + "\n"
            + Row(",", "O") + "\n"
            + Row("Tisza", "B-LOC") + "\n"
            + Row(".", "O") + "\n\n"
            + Row("Budapest", "B-LOC") + "\n"
            + Row(".", "O") + "\n";

        var document = Import(source);
        var article = document.Articles.Single();
        var repeatedImport = Import(source);

        Assert.Multiple(() =>
        {
            Assert.That(article.Text, Is.EqualTo("Kov\u00e1cs B\u00e9la, Tisza. Budapest."));
            Assert.That(article.Entities.Select(entity => (entity.Start, entity.End, entity.Type)).ToArray(),
                Is.EqualTo(new[] { (0, 11, "PER"), (13, 18, "LOC"), (20, 28, "LOC") }));
            Assert.That(document.Provenance?.Source, Is.EqualTo(NerKorCorpusImporter.SourceName));
            Assert.That(document.Provenance?.Revision, Is.EqualTo(NerKorCorpusImporter.Revision));
            Assert.That(document.Provenance?.License, Is.EqualTo("CC-BY-SA-4.0"));
            Assert.That(document.Provenance?.Split, Is.EqualTo("test"));
            Assert.That(document.Provenance?.FileCount, Is.EqualTo(1));
            Assert.That(document.Provenance?.SourceSha256, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(document.Provenance?.SourceSha256,
                Is.EqualTo(repeatedImport.Provenance?.SourceSha256));
            Assert.That(article.Split, Is.EqualTo("test"));
        });
    }

    [Test]
    public void Import_UsesDeclaredColumnsAndAttachesHungarianQuotes()
    {
        const string source = "# global.columns = CONLL:NER FORM UPOS\n"
            + "O\t\u201e\tPUNCT\n"
            + "B-LOC\tBudapest\tPROPN\n"
            + "O\t\u201c\tPUNCT\n"
            + "O\tma\tADV\n"
            + "O\t.\tPUNCT\n";

        var article = Import(source).Articles.Single();

        Assert.Multiple(() =>
        {
            Assert.That(article.Text, Is.EqualTo("\u201eBudapest\u201c ma."));
            Assert.That(article.Entities.Select(entity => (entity.Start, entity.End, entity.Type)).ToArray(),
                Is.EqualTo(new[] { (1, 9, "LOC") }));
        });
    }

    [Test]
    public void Import_AttachesCoNllupHyphenTokens()
    {
        const string source = "# global.columns = CONLL:NER FORM UPOS XPOS\n"
            + "B-PER\tDunai\tPROPN\t[/N][Nom]\n"
            + "I-PER\t-\tPUNCT\t[/N][Nom][Hyph:Hyph]\n"
            + "I-PER\tFerenc\tPROPN\t[/N][Nom]\n"
            + "O\t.\tPUNCT\t[Punct]\n";

        var article = Import(source).Articles.Single();

        Assert.Multiple(() =>
        {
            Assert.That(article.Text, Is.EqualTo("Dunai-Ferenc."));
            Assert.That(article.Text[article.Entities[0].Start..article.Entities[0].End],
                Is.EqualTo("Dunai-Ferenc"));
        });
    }

    [Test]
    public void Import_MapsNerKorDevelToBenchmarkDev()
    {
        var document = Import(Header + Row("Budapest", "B-LOC") + "\n", "dev");

        Assert.Multiple(() =>
        {
            Assert.That(document.Articles.Single().Split, Is.EqualTo("dev"));
            Assert.That(document.Provenance?.Split, Is.EqualTo("devel"));
        });
    }

    [Test]
    public void Import_RejectsIob2ContinuationWithoutMatchingStart()
    {
        var source = Header + Row("Orb\u00e1n", "I-PER") + "\n";
        var mismatchedType = Header
            + Row("Budapest", "B-LOC") + "\n"
            + Row("orsz\u00e1g", "I-ORG") + "\n";

        Assert.Multiple(() =>
        {
            Assert.That(
                () => Import(source),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("invalid IOB2 transition"));
            Assert.That(
                () => Import(mismatchedType),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("invalid IOB2 transition"));
        });
    }

    [Test]
    public void Import_RejectsUnsupportedTagsAndMalformedRows()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                () => Import(Header + Row("Budapest", "B-XXX") + "\n"),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("unsupported NER tag"));
            Assert.That(
                () => Import("# global.columns = FORM LEMMA\nBudapest\tBudapest\n"),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("FORM and CONLL:NER"));
            Assert.That(
                () => Import(Header + "Budapest\ttoo-few-fields\n"),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("tab-separated fields"));
        });
    }

    [Test]
    public void Import_RejectsEmptySourceAndUnsupportedSplit()
    {
        var root = CreateRoot("test", null);
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(() => NerKorCorpusImporter.Import(root, "test"),
                    Throws.TypeOf<InvalidDataException>().With.Message.Contains("No .conllup files"));
                Assert.That(() => NerKorCorpusImporter.Import(root, "train"),
                    Throws.ArgumentException.With.Message.Contains("split must be 'dev' or 'test'"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void EvaluationReports_IncludeCorpusAndModelProvenance()
    {
        var root = Path.Combine(Path.GetTempPath(), $"agitprop-nerkor-report-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var article = CorpusFile.FromMarkup("news-1", "NYTK-NerKor/news", "test", "[[Budapest|LOC]]");
            var document = new CorpusDocument
            {
                CorpusVersion = "nytk-nerkor-test-v1",
                Articles = [article],
                Provenance = new CorpusProvenance
                {
                    Source = NerKorCorpusImporter.SourceName,
                    SourceUrl = NerKorCorpusImporter.SourceUrl,
                    Revision = NerKorCorpusImporter.Revision,
                    License = NerKorCorpusImporter.License,
                    Split = "test",
                    FileCount = 1,
                    SourceSha256 = new string('a', 64)
                }
            };
            var corpusPath = Path.Combine(root, "corpus.json");
            CorpusFile.Save(document, corpusPath);
            var evaluation = NerEvaluator.Evaluate(article, Array.Empty<PredictedSpan>());
            var report = EvaluationReportBuilder.Build(
                document,
                corpusPath,
                [evaluation],
                "test",
                "model",
                NerModelIdentity.ModelSha256,
                512,
                64,
                1,
                "tool",
                ".NET",
                DateTimeOffset.UnixEpoch);
            var jsonPath = Path.Combine(root, "report.json");
            EvaluationReportBuilder.WriteJson(report, jsonPath);
            var markdown = EvaluationReportBuilder.RenderMarkdown(report);
            var json = File.ReadAllText(jsonPath);

            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(NerKorCorpusImporter.Revision));
                Assert.That(json, Does.Contain(NerModelIdentity.Repository));
                Assert.That(json, Does.Contain(NerModelIdentity.Revision));
                Assert.That(json, Does.Contain("sourceProvenance"));
                Assert.That(markdown, Does.Contain(NerKorCorpusImporter.License));
                Assert.That(markdown, Does.Contain(NerModelIdentity.Repository));
                Assert.That(markdown, Does.Contain(NerModelIdentity.Revision));
                Assert.That(markdown, Does.Contain(new string('a', 64)));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static CorpusDocument Import(string content, string split = "test")
    {
        var root = CreateRoot(split, content);
        try
        {
            return NerKorCorpusImporter.Import(root, split);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateRoot(string split, string? content)
    {
        var root = Path.Combine(Path.GetTempPath(), $"agitprop-nerkor-tests-{Guid.NewGuid():N}");
        var sourceSplit = split == "dev" ? "devel" : split;
        var sourceDirectory = Path.Combine(root, "data", sourceSplit, "news");
        Directory.CreateDirectory(sourceDirectory);
        if (content is not null)
        {
            File.WriteAllText(Path.Combine(sourceDirectory, "sample.conllup"), content);
        }

        return root;
    }

    private static string Row(string form, string tag) =>
        $"{form}\t{form}\tX\t_\t_\t{tag}\t{form}";
}
