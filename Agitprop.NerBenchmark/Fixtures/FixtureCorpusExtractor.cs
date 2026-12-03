using System.Text.Json;

using Agitprop.NerBenchmark.Corpus;

namespace Agitprop.NerBenchmark.Fixtures;

/// <summary>
/// Rebuilds the article text of the corpus from the offline parser fixtures. Annotations are added
/// afterwards, so extraction never needs the model.
/// </summary>
public static class FixtureCorpusExtractor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static CorpusDocument Extract(string fixturesDirectory, string corpusVersion)
    {
        if (!Directory.Exists(fixturesDirectory))
        {
            throw new DirectoryNotFoundException($"Fixture directory not found: {fixturesDirectory}");
        }

        var articles = new List<CorpusArticle>();
        foreach (var siteDirectory in Directory.GetDirectories(fixturesDirectory).OrderBy(dir => dir, StringComparer.Ordinal))
        {
            var testCasesPath = Path.Combine(siteDirectory, "testcases.json");
            if (!File.Exists(testCasesPath))
            {
                continue;
            }

            var site = Path.GetFileName(siteDirectory);
            var cases = JsonSerializer.Deserialize<List<FixtureCase>>(
                File.ReadAllText(testCasesPath), JsonOptions) ?? [];

            var index = 0;
            foreach (var testCase in cases)
            {
                var text = testCase.ExpectedContent?.Text;
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                index++;
                articles.Add(new CorpusArticle
                {
                    Id = $"{site}-{index}",
                    Source = site,
                    Split = "unassigned",
                    Url = string.IsNullOrWhiteSpace(testCase.Url) ? null : testCase.Url,
                    PublishedAt = testCase.ExpectedContent?.PublishDate?.ToString("O"),
                    Text = text
                });
            }
        }

        if (articles.Count == 0)
        {
            throw new InvalidOperationException($"No article text found under {fixturesDirectory}.");
        }

        return new CorpusDocument
        {
            CorpusVersion = corpusVersion,
            CreatedOn = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            Articles = articles
        };
    }

    private sealed class FixtureCase
    {
        public string? Url { get; set; }
        public ExpectedContent? ExpectedContent { get; set; }
    }

    private sealed class ExpectedContent
    {
        public string? Text { get; set; }
        public DateTimeOffset? PublishDate { get; set; }
    }
}
