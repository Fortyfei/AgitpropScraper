using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;
using Agitprop.Scraper.NLPService;

namespace Agitprop.UnitTests;

public class NerModelManifestTests
{
    [Test]
    public void EnsureLocalAssets_AcceptsManifestWithMatchingLocalAssetHashes()
    {
        var root = CreateRoot();
        try
        {
            var hashes = CreateAssets(root);
            var manifestPath = WriteManifest(root, hashes);
            var manifest = NerModelManifest.Load(manifestPath);

            Assert.DoesNotThrow(() => NerModelProvisioner.EnsureLocalAssets(
                root, manifest, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Load_RejectsManifestWithMissingAssetHash()
    {
        var root = CreateRoot();
        try
        {
            var hashes = CreateAssets(root);
            hashes.Remove("tokenizer.json");
            var manifestPath = WriteManifest(root, hashes);

            var exception = Assert.Throws<InvalidDataException>(() => NerModelManifest.Load(manifestPath));

            Assert.That(exception!.Message, Does.Contain("tokenizer.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void EnsureLocalAssets_RejectsAssetWithMismatchingHash()
    {
        var root = CreateRoot();
        try
        {
            var hashes = CreateAssets(root);
            hashes["model.onnx"] = new string('0', 64);
            var manifest = NerModelManifest.Load(WriteManifest(root, hashes));

            var exception = Assert.Throws<InvalidDataException>(() =>
                NerModelProvisioner.EnsureLocalAssets(
                    root, manifest, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));

            Assert.That(exception!.Message, Does.Contain("model.onnx"));
            Assert.That(exception.Message, Does.Contain("SHA-256"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void EvaluationReport_PreservesManifestModelProvenanceInJsonAndMarkdown()
    {
        var root = CreateRoot();
        try
        {
            const string source = "https://huggingface.co/example/candidate";
            const string revision = "candidate-revision";
            var article = new CorpusArticle
            {
                Id = "article-1",
                Source = "test",
                Split = "test",
                Text = "Test article",
                Entities = []
            };
            var document = new CorpusDocument
            {
                CorpusVersion = "test-corpus",
                CreatedOn = "2026-12-24",
                Articles = [article]
            };
            var corpusPath = Path.Combine(root, "corpus.json");
            CorpusFile.Save(document, corpusPath);
            var report = EvaluationReportBuilder.Build(
                document,
                corpusPath,
                [NerEvaluator.Evaluate(article, [])],
                "test",
                "candidate-model",
                new string('a', 64),
                512,
                64,
                1,
                "tool",
                ".NET",
                DateTimeOffset.UnixEpoch,
                source,
                revision);
            var jsonPath = Path.Combine(root, "report.json");

            EvaluationReportBuilder.WriteJson(report, jsonPath);
            var json = File.ReadAllText(jsonPath);
            var markdown = EvaluationReportBuilder.RenderMarkdown(report);
            var customRevisionMarkdown = EvaluationReportBuilder.RenderMarkdown(report with
            {
                ModelSource = NerModelIdentity.Repository,
                ModelRevision = NerModelIdentity.Revision,
                ModelSha256 = new string('b', 64)
            });

            Assert.Multiple(() =>
            {
                Assert.That(report.HasModelManifest, Is.True);
                Assert.That(json, Does.Contain(source));
                Assert.That(json, Does.Contain(revision));
                Assert.That(markdown, Does.Contain(source));
                Assert.That(markdown, Does.Contain(revision));
                Assert.That(customRevisionMarkdown, Does.Contain("--manifest <model-manifest.json>"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ner-manifest-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static Dictionary<string, string> CreateAssets(string directory)
    {
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (fileName, contents) in new[]
                 {
                     ("model.onnx", "model"),
                     ("tokenizer.json", "tokenizer"),
                     ("config.json", "config")
                 })
        {
            File.WriteAllText(Path.Combine(directory, fileName), contents);
            assets[fileName] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)))
                .ToLowerInvariant();
        }

        return assets;
    }

    private static string WriteManifest(string directory, IReadOnlyDictionary<string, string> hashes)
    {
        var path = Path.Combine(directory, "manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            source = "https://huggingface.co/example/candidate",
            revision = "candidate-revision",
            assets = hashes
        }));
        return path;
    }
}
