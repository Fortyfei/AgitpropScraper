using System.CommandLine;
using System.Text.Json;

using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;
using Agitprop.NerBenchmark.Fixtures;
using Agitprop.Scraper.NLPService;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

var rootCommand = new RootCommand("Agitprop NER corpus benchmark");

rootCommand.AddCommand(CreateEvaluateCommand());
rootCommand.AddCommand(CreateExtractCommand());
rootCommand.AddCommand(CreatePreannotateCommand());
rootCommand.AddCommand(CreateAnnotateCommand());

return await rootCommand.InvokeAsync(args);

static Command CreateEvaluateCommand()
{
    var corpusOption = new Option<FileInfo>(["--corpus", "-c"], "Corpus JSON file.")
    {
        IsRequired = true
    };
    var outputOption = new Option<DirectoryInfo>(
        ["--output", "-o"],
        () => new DirectoryInfo("ner-reports"),
        "Directory for the JSON and Markdown reports.");
    var modelOption = new Option<string?>(
        ["--model-directory", "-m"],
        "Directory with model.onnx, tokenizer.json and config.json. Defaults to the service default.");
    var splitOption = new Option<string>(
        ["--split", "-s"],
        () => "all",
        "Article split to evaluate: dev, test, unassigned or all.");
    splitOption.FromAmong("dev", "test", "unassigned", "all");
    var nameOption = new Option<string>(
        "--name",
        () => "baseline",
        "Report file name prefix.");

    var command = new Command("evaluate", "Runs the recognizer over a corpus and writes P/R/F1 reports.")
    {
        corpusOption,
        outputOption,
        modelOption,
        splitOption,
        nameOption
    };

    command.SetHandler(
        async (FileInfo corpus, DirectoryInfo output, string? modelDirectory, string split, string name) =>
        {
            var document = CorpusFile.Load(corpus.FullName);
            var articles = document.Articles
                .Where(article => split == "all" ? article.Split != "unassigned" : article.Split == split)
                .ToList();
            if (articles.Count == 0)
            {
                throw new InvalidOperationException($"The corpus has no articles in split '{split}'.");
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(modelDirectory is null
                    ? new Dictionary<string, string?>()
                    : new Dictionary<string, string?> { ["NLP:ModelDirectory"] = modelDirectory })
                .Build();

            using var recognizer = new NamedEntityRecognizer(
                NullLogger<NamedEntityRecognizer>.Instance, configuration);

            var evaluations = articles.Select(article =>
            {
                var predicted = recognizer.AnalyzeSpans(article.Text)
                    .Select(span => new PredictedSpan(span.Start, span.End, span.Type))
                    .ToList();
                return NerEvaluator.Evaluate(article, predicted);
            }).ToList();

            var resolvedModelDirectory = modelDirectory
                ?? Path.Combine(AppContext.BaseDirectory, "ner-model");
            var modelPath = Path.Combine(resolvedModelDirectory, "model.onnx");

            var report = EvaluationReportBuilder.Build(
                document,
                corpus.FullName,
                evaluations,
                split,
                resolvedModelDirectory,
                File.Exists(modelPath) ? CorpusFile.ComputeSha256(modelPath) : null,
                typeof(EvaluationReportBuilder).Assembly.GetName().Version?.ToString() ?? "unknown",
                Environment.Version.ToString(),
                DateTimeOffset.UtcNow);

            Directory.CreateDirectory(output.FullName);
            var baseName = $"ner-{name}-{split}";
            var jsonPath = Path.Combine(output.FullName, baseName + ".json");
            var markdownPath = Path.Combine(output.FullName, baseName + ".md");
            EvaluationReportBuilder.WriteJson(report, jsonPath);
            EvaluationReportBuilder.WriteMarkdown(report, markdownPath);

            Console.WriteLine(
                $"Articles: {report.ArticleCount}, gold: {report.GoldCount}, predicted: {report.PredictedCount}");
            Console.WriteLine(
                $"Precision: {report.Metrics.Precision:0.000}, Recall: {report.Metrics.Recall:0.000}, "
                + $"F1: {report.Metrics.F1:0.000} (TP {report.Metrics.TruePositives}, "
                + $"FP {report.Metrics.FalsePositives}, FN {report.Metrics.FalseNegatives})");
            foreach (var warning in report.Warnings)
            {
                Console.WriteLine($"warning: {warning}");
            }

            Console.WriteLine($"Reports: {jsonPath} | {markdownPath}");
        },
        corpusOption,
        outputOption,
        modelOption,
        splitOption,
        nameOption);

    return command;
}

static Command CreateExtractCommand()
{
    var fixturesOption = new Option<DirectoryInfo>(
        ["--fixtures", "-f"],
        "TestData directory that contains one folder per source.")
    {
        IsRequired = true
    };
    var outputOption = new Option<FileInfo>(["--output", "-o"], "Corpus JSON file to write.")
    {
        IsRequired = true
    };
    var versionOption = new Option<string>(
        "--corpus-version",
        "Corpus version recorded in the file, e.g. ner-corpus-v1.")
    {
        IsRequired = true
    };

    var command = new Command("extract", "Builds an unannotated corpus skeleton from the offline parser fixtures.")
    {
        fixturesOption,
        outputOption,
        versionOption
    };

    command.SetHandler((DirectoryInfo fixtures, FileInfo output, string corpusVersion) =>
    {
        var document = FixtureCorpusExtractor.Extract(fixtures.FullName, corpusVersion);
        output.Directory?.Create();
        CorpusFile.Save(document, output.FullName);
        Console.WriteLine($"Wrote {document.Articles.Count} articles to {output.FullName}");
    }, fixturesOption, outputOption, versionOption);

    return command;
}

static Command CreatePreannotateCommand()
{
    var corpusOption = new Option<FileInfo>(["--corpus", "-c"], "Corpus JSON file.") { IsRequired = true };
    var markupOption = new Option<DirectoryInfo>(["--markup", "-k"], "Directory to write one markup file per article.") { IsRequired = true };
    var modelOption = new Option<string?>(
        ["--model-directory", "-m"],
        "Directory with model.onnx, tokenizer.json and config.json. Defaults to the service default.");

    var command = new Command(
        "preannotate",
        "Writes the model's raw spans as [[surface|TYPE]] markup so an annotator can correct them.")
    {
        corpusOption,
        markupOption,
        modelOption
    };

    command.SetHandler((FileInfo corpus, DirectoryInfo markup, string? modelDirectory) =>
    {
        var document = CorpusFile.Load(corpus.FullName);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(modelDirectory is null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?> { ["NLP:ModelDirectory"] = modelDirectory })
            .Build();

        using var recognizer = new NamedEntityRecognizer(
            NullLogger<NamedEntityRecognizer>.Instance, configuration);

        Directory.CreateDirectory(markup.FullName);
        foreach (var article in document.Articles)
        {
            var spans = recognizer.AnalyzeSpans(article.Text)
                .Select(span => new PredictedSpan(span.Start, span.End, span.Type))
                .ToList();
            var markupArticle = new CorpusArticle
            {
                Id = article.Id,
                Text = article.Text,
                Entities = spans
                    .Select(span => new CorpusAnnotation { Start = span.Start, End = span.End, Type = span.Type })
                    .ToList()
            };
            File.WriteAllText(
                Path.Combine(markup.FullName, article.Id + ".txt"),
                CorpusFile.ToMarkup(markupArticle));
        }

        Console.WriteLine($"Wrote markup for {document.Articles.Count} articles to {markup.FullName}");
    }, corpusOption, markupOption, modelOption);

    return command;
}

static Command CreateAnnotateCommand()
{
    var corpusOption = new Option<FileInfo>(["--corpus", "-c"], "Unannotated corpus JSON (source texts).") { IsRequired = true };
    var markupOption = new Option<DirectoryInfo>(["--markup", "-k"], "Directory with one markup file per article.") { IsRequired = true };
    var splitsOption = new Option<FileInfo>(
        ["--splits", "-s"],
        "JSON object that maps split names to article id arrays, e.g. {\"dev\": [\"telex-1\"]}.")
    {
        IsRequired = true
    };
    var outputOption = new Option<FileInfo>(["--output", "-o"], "Annotated corpus JSON to write.") { IsRequired = true };

    var command = new Command(
        "annotate",
        "Converts reviewed markup files and the split assignment into the annotated corpus.")
    {
        corpusOption,
        markupOption,
        splitsOption,
        outputOption
    };

    command.SetHandler((FileInfo corpus, DirectoryInfo markup, FileInfo splits, FileInfo output) =>
    {
        var document = CorpusFile.Load(corpus.FullName);
        var assignment = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(
            File.ReadAllText(splits.FullName), CorpusFile.JsonOptions)
            ?? throw new CorpusValidationException("The split file is empty.");

        var splitById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (split, ids) in assignment)
        {
            if (!CorpusSchema.Splits.Contains(split, StringComparer.Ordinal))
            {
                throw new CorpusValidationException($"Unsupported split '{split}' in the split file.");
            }

            foreach (var id in ids)
            {
                if (!splitById.TryAdd(id, split))
                {
                    throw new CorpusValidationException($"Article '{id}' is assigned to more than one split.");
                }
            }
        }

        var annotated = new List<CorpusArticle>();
        foreach (var article in document.Articles)
        {
            if (!splitById.TryGetValue(article.Id, out var split))
            {
                throw new CorpusValidationException($"Article '{article.Id}' has no split assignment.");
            }

            var markupPath = Path.Combine(markup.FullName, article.Id + ".txt");
            if (!File.Exists(markupPath))
            {
                throw new CorpusValidationException($"Missing markup file for article '{article.Id}'.");
            }

            var result = CorpusFile.FromMarkup(
                article.Id, article.Source, split, File.ReadAllText(markupPath),
                article.Url, article.PublishedAt);

            if (!string.Equals(result.Text, article.Text, StringComparison.Ordinal))
            {
                throw new CorpusValidationException(
                    $"Markup for article '{article.Id}' changes the article text. "
                    + "Only [[surface|TYPE]] spans may be added.");
            }

            annotated.Add(result);
        }

        var unknown = splitById.Keys.Except(document.Articles.Select(article => article.Id), StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new CorpusValidationException(
                $"The split file references unknown articles: {string.Join(", ", unknown)}.");
        }

        document.Articles = annotated;
        CorpusFile.Validate(document, output.FullName);
        CorpusFile.Save(document, output.FullName);

        Console.WriteLine(
            $"Wrote {annotated.Count} annotated articles "
            + $"({annotated.Sum(article => article.Entities.Count)} entities) to {output.FullName}");
    }, corpusOption, markupOption, splitsOption, outputOption);

    return command;
}
