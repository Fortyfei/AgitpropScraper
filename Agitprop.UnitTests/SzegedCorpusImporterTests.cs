using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;
using Agitprop.Scraper.NLPService;

namespace Agitprop.UnitTests;

public class SzegedCorpusImporterTests
{
    private const string LicenseText =
        "Hungarian Named Entity Corpus of Business Newswire Texts 1.0\n"
        + "Release 1.0. Copyright 2006 by University of Szeged. All rights reserved.\n"
        + "Permission to use, copy, modify and distribute this database is granted.\n"
        + "THIS DATABASE IS PROVIDED AS IS without warranty.\n"
        + "Reference: Highly accurate Named Entity corpus for Hungarian, LREC 2006.\n";

    [Test]
    public void Import_ConvertsIob1SpansAndKeepsAdjacentSameTypeEntitiesSeparate()
    {
        const string source =
            "Kov\u00e1cs\tI-PER\n"
            + "B\u00e9la\tI-PER\n"
            + "P\u00e9ter\tB-PER\n"
            + "Budapest\tI-LOC\n"
            + "Magyar\tI-ORG\n"
            + "Bank \tI-ORG\n"
            + ".\t0\n\n"
            + "Orb\u00e1n\tI-PER\n";
        var root = CreateRoot();
        try
        {
            var archivePath = CreateArchive(root, source);
            var document = SzegedCorpusImporter.Import(archivePath);
            var article = document.Articles.Single();

            Assert.Multiple(() =>
            {
                Assert.That(article.Text, Is.EqualTo(
                    "Kov\u00e1cs B\u00e9la P\u00e9ter Budapest Magyar Bank.\nOrb\u00e1n"));
                Assert.That(article.Entities.Select(entity => (entity.Start, entity.End, entity.Type)).ToArray(),
                    Is.EqualTo(new[]
                    {
                        (0, 11, "PER"),
                        (12, 17, "PER"),
                        (18, 26, "LOC"),
                        (27, 38, "ORG"),
                        (40, 45, "PER")
                    }));
                Assert.That(article.Entities.All(entity =>
                    article.Text[entity.Start..entity.End].Length == entity.End - entity.Start), Is.True);
                Assert.That(document.Provenance?.Split, Is.EqualTo("business"));
                Assert.That(document.Provenance?.Revision, Is.EqualTo(SzegedCorpusImporter.Revision));
                Assert.That(document.Provenance?.SourceSha256, Does.Match("^[0-9a-f]{64}$"));
                Assert.That(document.Provenance?.ArchiveSha256, Does.Match("^[0-9a-f]{64}$"));
                Assert.That(document.Provenance?.LicenseText, Does.Contain("Copyright 2006"));
                Assert.That(document.Provenance?.Citation, Does.Contain("LREC 2006"));
                Assert.That(document.Provenance?.Limitations, Does.Contain("2002"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Import_DecodesWindows1250Corpus()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var source = " \u00c1rv\u00edz \tI-LOC\n";
        var root = CreateRoot();
        try
        {
            var archivePath = CreateArchive(root, source, Encoding.GetEncoding(1250));
            var article = SzegedCorpusImporter.Import(archivePath).Articles.Single();

            Assert.Multiple(() =>
            {
                Assert.That(article.Text, Is.EqualTo("\u00c1rv\u00edz"));
                Assert.That(article.Text[article.Entities[0].Start..article.Entities[0].End],
                    Is.EqualTo("\u00c1rv\u00edz"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Import_RejectsMalformedRowsTagsAndMissingLicense()
    {
        var root = CreateRoot();
        try
        {
            var malformed = CreateArchive(root, "bad-row\n");
            var unknownTag = CreateArchive(root, "Budapest\tB-UNKNOWN\n");
            var missingLicense = CreateArchive(root, "Budapest\t0\n", includeLicense: false);

            Assert.Multiple(() =>
            {
                Assert.That(() => SzegedCorpusImporter.Import(malformed),
                    Throws.TypeOf<CorpusValidationException>().With.Message.Contains("two tab-separated fields"));
                Assert.That(() => SzegedCorpusImporter.Import(unknownTag),
                    Throws.TypeOf<CorpusValidationException>().With.Message.Contains("unsupported NER tag"));
                Assert.That(() => SzegedCorpusImporter.Import(missingLicense),
                    Throws.TypeOf<InvalidDataException>().With.Message.Contains("License.txt"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void CorpusProvenance_RejectsMalformedOptionalHashes()
    {
        var root = CreateRoot();
        try
        {
            var archivePath = CreateArchive(root, "Budapest\tI-LOC\n");
            var document = SzegedCorpusImporter.Import(archivePath);
            document.Provenance!.ArchiveSha256 = "bad";

            Assert.That(
                () => CorpusFile.Validate(document, "test"),
                Throws.TypeOf<CorpusValidationException>().With.Message.Contains("provenance"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void EvaluationReport_IncludesSzegedLicenseCitationAndArchiveHashes()
    {
        var root = CreateRoot();
        try
        {
            var archivePath = CreateArchive(root, "Budapest\tI-LOC\n");
            var document = SzegedCorpusImporter.Import(archivePath);
            var article = document.Articles.Single();
            var corpusPath = Path.Combine(root, "corpus.json");
            CorpusFile.Save(document, corpusPath);
            var evaluation = NerEvaluator.Evaluate(article, Array.Empty<PredictedSpan>());
            var report = EvaluationReportBuilder.Build(
                document,
                corpusPath,
                [evaluation],
                "unassigned",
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
            var json = File.ReadAllText(jsonPath);
            using var jsonDocument = JsonDocument.Parse(json);
            var sourceProvenance = jsonDocument.RootElement.GetProperty("sourceProvenance");
            var markdown = EvaluationReportBuilder.RenderMarkdown(report);

            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(SzegedCorpusImporter.SourceUrl));
                Assert.That(json, Does.Contain(SzegedCorpusImporter.Revision));
                Assert.That(json, Does.Contain("archiveSha256"));
                Assert.That(json, Does.Contain("License.txt"));
                Assert.That(sourceProvenance.GetProperty("citation").GetString(),
                    Is.EqualTo(SzegedCorpusImporter.Citation));
                Assert.That(sourceProvenance.GetProperty("licenseText").GetString(),
                    Does.Contain("Copyright 2006"));
                Assert.That(markdown, Does.Contain("Required source license notice"));
                Assert.That(markdown, Does.Contain("Copyright 2006"));
                Assert.That(markdown, Does.Contain("third-party rights"));
                Assert.That(markdown, Does.Contain("10,529 ORG spans"));
                Assert.That(markdown, Does.Contain("evaluation includes only 1 article"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"szeged-import-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static string CreateArchive(
        string root,
        string corpus,
        Encoding? corpusEncoding = null,
        bool includeLicense = true)
    {
        var path = Path.Combine(root, $"fixture-{Guid.NewGuid():N}.zip");
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        AddEntry(archive, "hun_ner_corpus.txt", (corpusEncoding ?? Encoding.UTF8).GetBytes(corpus));
        AddEntry(archive, "readme.txt", Encoding.UTF8.GetBytes("MTIEco business news articles from 2002."));
        if (includeLicense)
        {
            AddEntry(archive, "License.txt", Encoding.UTF8.GetBytes(LicenseText));
        }

        AddEntry(archive, "Authors.txt", Encoding.UTF8.GetBytes("Szeged corpus authors."));
        return path;
    }

    private static void AddEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var output = entry.Open();
        output.Write(content);
    }
}
