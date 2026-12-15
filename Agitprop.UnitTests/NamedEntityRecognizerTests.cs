using Agitprop.Scraper.NLPService;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agitprop.UnitTests;

public class NamedEntityRecognizerTests
{
    private static readonly string[] Labels =
    [
        "B-LOC", "B-MISC", "B-ORG", "B-PER",
        "I-LOC", "I-MISC", "I-ORG", "I-PER", "O"
    ];

    [Test]
    public async Task AnalyzeSingleAsync_CombinesSubwordsAndKeepsOriginalSurfaceForms()
    {
        var model = new RecordingNerModel(new Dictionary<int, int>
        {
            [12] = 3,
            [10] = 0,
            [11] = 4,
            [15] = 0
        });
        using var recognizer = CreateRecognizer(model);

        var result = await recognizer.AnalyzeSingleAsync("Kovács Szeged vármegye, Szentendre");

        Assert.That(result.All.Select(entity => (entity.Name, entity.Type)), Is.EqualTo(new[]
        {
            ("Kovács", "PER"),
            ("Szeged vármegye", "LOC"),
            ("Szentendre", "LOC")
        }));
    }

    [Test]
    public async Task AnalyzeSingleAsync_DeduplicatesBySurfaceNameAndTypeInFirstSeenOrder()
    {
        var model = new RecordingNerModel(new Dictionary<int, int>
        {
            [10] = 0,
            [13] = 0
        });
        using var recognizer = CreateRecognizer(model);

        var result = await recognizer.AnalyzeSingleAsync("Szeged, Budapest, Szeged");

        Assert.That(result.All.Select(entity => entity.Name), Is.EqualTo(new[] { "Szeged", "Budapest" }));
        Assert.That(result.All.Select(entity => entity.Type), Is.All.EqualTo("LOC"));
    }

    [Test]
    public async Task AnalyzeSingleAsync_DeduplicatesCaseInsensitiveSurfaceForms()
    {
        var model = new RecordingNerModel(new Dictionary<int, int>
        {
            [10] = 0,
            [19] = 0
        });
        using var recognizer = CreateRecognizer(model);

        var result = await recognizer.AnalyzeSingleAsync("Szeged, szeged");

        Assert.That(result.All.Select(entity => entity.Name), Is.EqualTo(new[] { "Szeged" }));
    }

    [Test]
    public async Task AnalyzeBatchAsync_PreservesInputOrderAndEmptyResults()
    {
        var model = new RecordingNerModel(new Dictionary<int, int>
        {
            [12] = 3
        });
        using var recognizer = CreateRecognizer(model);

        var results = await recognizer.AnalyzeBatchAsync(["no entity", "Kovács", ""]);

        Assert.Multiple(() =>
        {
            Assert.That(results, Has.Length.EqualTo(3));
            Assert.That(results[0].All, Is.Empty);
            Assert.That(results[1].All.Single().Name, Is.EqualTo("Kovács"));
            Assert.That(results[1].All.Single().Type, Is.EqualTo("PER"));
            Assert.That(results[2].All, Is.Empty);
        });
    }

    [Test]
    public async Task AnalyzeSingleAsync_WithEmptyTextDoesNotRunInference()
    {
        var model = new RecordingNerModel(new Dictionary<int, int>());
        using var recognizer = CreateRecognizer(model);

        var result = await recognizer.AnalyzeSingleAsync("");

        Assert.Multiple(() =>
        {
            Assert.That(result.All, Is.Empty);
            Assert.That(model.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task AnalyzeSpans_KeepsRepeatedOccurrencesBeforeDeduplication()    {
        var model = new RecordingNerModel(new Dictionary<int, int>
        {
            [10] = 0,
            [13] = 0
        });
        using var recognizer = CreateRecognizer(model);

        var spans = recognizer.AnalyzeSpans("Szeged, Budapest, Szeged");
        var deduplicated = await recognizer.AnalyzeSingleAsync("Szeged, Budapest, Szeged");

        Assert.Multiple(() =>
        {
            Assert.That(spans.Select(span => (span.Start, span.End, span.Text, span.Type)),
                Is.EqualTo(new[]
                {
                    (0, 6, "Szeged", "LOC"),
                    (8, 16, "Budapest", "LOC"),
                    (18, 24, "Szeged", "LOC")
                }));
            Assert.That(deduplicated.All.Select(entity => entity.Name),
                Is.EqualTo(new[] { "Szeged", "Budapest" }));
        });
    }

    [Test]
    public void Constructor_RejectsWindowAboveTheModelPositionLimit()
    {
        Assert.That(
            () => CreateRecognizer(new RecordingNerModel(new Dictionary<int, int>()), maximumModelTokens: 600),
            Throws.TypeOf<ArgumentOutOfRangeException>()
                .With.Message.Contains("at most 512 positions"));
    }

    [Test]
    public void Constructor_RejectsOverlapThatIsNotSmallerThanTheWindow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                () => CreateRecognizer(new RecordingNerModel(new Dictionary<int, int>()), 128, 128),
                Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(
                () => CreateRecognizer(new RecordingNerModel(new Dictionary<int, int>()), 128, -1),
                Throws.TypeOf<ArgumentOutOfRangeException>());
        });
    }

    [Test]
    public async Task AnalyzeSingleAsync_SmallerWindowKeepsEntitiesThatFitInOneWindow()
    {
        var predictions = new Dictionary<int, int> { [10] = 0, [13] = 0 };
        using var wide = CreateRecognizer(new RecordingNerModel(predictions));
        using var narrow = CreateRecognizer(new RecordingNerModel(predictions), 128, 32);

        var wideResult = await wide.AnalyzeSingleAsync("Szeged, Budapest");
        var narrowResult = await narrow.AnalyzeSingleAsync("Szeged, Budapest");

        Assert.That(
            narrowResult.All.Select(entity => (entity.Name, entity.Type)),
            Is.EqualTo(wideResult.All.Select(entity => (entity.Name, entity.Type))));
    }

    private static NamedEntityRecognizer CreateRecognizer(
        RecordingNerModel model,
        int maximumModelTokens = 512,
        int chunkOverlapTokens = 64)
    {
        var tokenizer = new NerTokenizer(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["[UNK]"] = 1,
                ["[CLS]"] = 2,
                ["[SEP]"] = 3,
                ["Kovács"] = 12,
                ["Szeged"] = 10,
                ["vármegye"] = 11,
                ["Budapest"] = 13,
                ["no"] = 14,
                ["entity"] = 17,
                [","] = 18,
                ["Szent"] = 15,
                ["##endre"] = 16,
                ["szeged"] = 19
            },
            "[UNK]",
            "##",
            100);
        return new NamedEntityRecognizer(
            tokenizer,
            model,
            Labels,
            NullLogger<NamedEntityRecognizer>.Instance,
            maximumModelTokens,
            chunkOverlapTokens);
    }

    private sealed class RecordingNerModel(IReadOnlyDictionary<int, int> labelByTokenId) : INerModel
    {
        public int CallCount { get; private set; }

        public float[] Predict(long[] inputIds)
        {
            CallCount++;
            var scores = new float[inputIds.Length * Labels.Length];
            for (var tokenIndex = 0; tokenIndex < inputIds.Length; tokenIndex++)
            {
                var labelIndex = labelByTokenId.TryGetValue((int)inputIds[tokenIndex], out var predictedLabel)
                    ? predictedLabel
                    : 8;
                scores[tokenIndex * Labels.Length + labelIndex] = 1;
            }

            return scores;
        }

        public void Dispose()
        {
        }
    }
}
