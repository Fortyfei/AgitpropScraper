using System.CommandLine;
using System.Text.Json;

using Agitprop.NerBenchmark.Corpus;
using Agitprop.NerBenchmark.Evaluation;
using Agitprop.NerBenchmark.Fixtures;
using Agitprop.NerBenchmark.Tokenization;
using Agitprop.Scraper.NLPService;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

var rootCommand = new RootCommand("Agitprop NER corpus benchmark");

rootCommand.AddCommand(CreateEvaluateCommand());
rootCommand.AddCommand(CreateExtractCommand());
rootCommand.AddCommand(CreateImportNerKorCommand());
rootCommand.AddCommand(CreateImportSzegedCommand());
rootCommand.AddCommand(CreatePreannotateCommand());
rootCommand.AddCommand(CreateAnnotateCommand());
rootCommand.AddCommand(CreateModelInfoCommand());
rootCommand.AddCommand(CreateTokenizeCommand());
rootCommand.AddCommand(CreateEvaluateResolutionCommand());
rootCommand.AddCommand(CreateLabelCandidatesCommand());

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
    var manifestOption = new Option<string?>(
        ["--manifest", "-M"],
        "Path to a model manifest JSON file (opt-in candidate model; requires --model-directory).");
    var splitOption = new Option<string>(
        ["--split", "-s"],
        () => "all",
        "Article split to evaluate: dev, test, unassigned or all.");
    splitOption.FromAmong("dev", "test", "unassigned", "all");
    var nameOption = new Option<string>(
        "--name",
        () => "baseline",
        "Report file name prefix.");
    var windowOption = new Option<int?>(
        "--max-tokens",
        "NER window size in model tokens. Defaults to the recognizer's 512.");
    var overlapOption = new Option<int?>(
        "--overlap",
        "NER window overlap in model tokens. Defaults to the recognizer's 64.");

    var command = new Command("evaluate", "Runs the recognizer over a corpus and writes P/R/F1 reports.")
    {
        corpusOption,
        outputOption,
        modelOption,
        manifestOption,
        splitOption,
        nameOption,
        windowOption,
        overlapOption
    };

    command.SetHandler(
        async (FileInfo corpus, DirectoryInfo output, string? modelDirectory, string split, string name,
            int? maxTokens, int? overlap, string? manifestPath) =>
        {
            if (manifestPath is not null && string.IsNullOrWhiteSpace(modelDirectory))
            {
                throw new InvalidOperationException(
                    "Candidate model evaluation requires an explicit --model-directory.");
            }

            var manifest = manifestPath is null ? null : NerModelManifest.Load(manifestPath);
            var document = CorpusFile.Load(corpus.FullName);
            var articles = document.Articles
                .Where(article => split == "all" ? article.Split != "unassigned" : article.Split == split)
                .ToList();
            if (articles.Count == 0)
            {
                throw new InvalidOperationException($"The corpus has no articles in split '{split}'.");
            }

            var settings = new Dictionary<string, string?>();
            if (modelDirectory is not null)
            {
                settings["NLP:ModelDirectory"] = modelDirectory;
            }

            if (manifestPath is not null)
            {
                settings["NLP:ModelManifest"] = manifestPath;
            }

            if (maxTokens is not null)
            {
                settings["NLP:WindowTokens"] = maxTokens.Value.ToString();
            }

            if (overlap is not null)
            {
                settings["NLP:WindowOverlapTokens"] = overlap.Value.ToString();
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            using var recognizer = new NamedEntityRecognizer(
                NullLogger<NamedEntityRecognizer>.Instance, configuration);

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var evaluations = articles.Select(article =>
            {
                var predicted = recognizer.AnalyzeSpans(article.Text)
                    .Select(span => new PredictedSpan(span.Start, span.End, span.Type))
                    .ToList();
                return NerEvaluator.Evaluate(article, predicted);
            }).ToList();
            stopwatch.Stop();
            var totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;

            var resolvedModelDirectory = modelDirectory
                ?? Path.Combine(AppContext.BaseDirectory, "ner-model");
            var modelPath = Path.Combine(resolvedModelDirectory, "model.onnx");
            var windowLabel = maxTokens is null && overlap is null
                ? "default"
                : $"t{maxTokens?.ToString() ?? "default"}o{overlap?.ToString() ?? "default"}";

            var report = EvaluationReportBuilder.Build(
                document,
                corpus.FullName,
                evaluations,
                split,
                resolvedModelDirectory,
                File.Exists(modelPath) ? CorpusFile.ComputeSha256(modelPath) : null,
                recognizer.WindowTokens,
                recognizer.WindowOverlapTokens,
                totalMilliseconds,
                typeof(EvaluationReportBuilder).Assembly.GetName().Version?.ToString() ?? "unknown",
                Environment.Version.ToString(),
                DateTimeOffset.UtcNow,
                manifest?.Source,
                manifest?.Revision);

            Directory.CreateDirectory(output.FullName);
            var baseName = $"ner-{name}-{split}-{windowLabel}";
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
            Console.WriteLine(
                $"Window: {report.WindowTokens}/{report.WindowOverlapTokens}; "
                + $"{report.TotalMilliseconds:0} ms total, {report.MeanArticleMilliseconds:0} ms per article");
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
        nameOption,
        windowOption,
        overlapOption,
        manifestOption);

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

static Command CreateImportNerKorCommand()
{
    var repositoryOption = new Option<DirectoryInfo>(
        ["--repository-root", "-r"],
        "Root of a local NYTK-NerKor checkout at the pinned revision.")
    {
        IsRequired = true
    };
    var splitOption = new Option<string>(["--split", "-s"], () => "test", "NYTK-NerKor split: dev or test.");
    splitOption.FromAmong("dev", "test");
    var outputOption = new Option<FileInfo>(["--output", "-o"], "Corpus JSON file to write.")
    {
        IsRequired = true
    };

    var command = new Command(
        "import-nerkor",
        "Imports a pinned NYTK-NerKor split from a local checkout without embedding corpus data in the repository.")
    {
        repositoryOption,
        splitOption,
        outputOption
    };

    command.SetHandler((DirectoryInfo repository, string split, FileInfo output) =>
    {
        var document = NerKorCorpusImporter.Import(repository.FullName, split);
        output.Directory?.Create();
        CorpusFile.Save(document, output.FullName);
        Console.WriteLine(
            $"Wrote {document.Articles.Count} articles from {document.Provenance!.FileCount} files "
            + $"(SHA-256 {document.Provenance.SourceSha256}) to {output.FullName}");
    }, repositoryOption, splitOption, outputOption);

    return command;
}

static Command CreateImportSzegedCommand()
{
    var archiveOption = new Option<FileInfo>(
        ["--archive", "-a"],
        "Path to the official Szeged business_NER.zip archive.")
    {
        IsRequired = true
    };
    var outputOption = new Option<FileInfo>(["--output", "-o"], "Corpus JSON file to write.")
    {
        IsRequired = true
    };

    var command = new Command(
        "import-szeged",
        "Imports the official Szeged business NER corpus from a local licensed archive.")
    {
        archiveOption,
        outputOption
    };

    command.SetHandler((FileInfo archive, FileInfo output) =>
    {
        var document = SzegedCorpusImporter.Import(archive.FullName);
        output.Directory?.Create();
        CorpusFile.Save(document, output.FullName);
        Console.WriteLine(
            $"Wrote {document.Articles.Count} articles from {document.Provenance!.Source} "
            + $"(archive SHA-256 {document.Provenance.ArchiveSha256}) to {output.FullName}");
    }, archiveOption, outputOption);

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

static Command CreateEvaluateResolutionCommand()
{
    var corpusOption = new Option<FileInfo>(["--corpus", "-c"], "Corpus JSON file.") { IsRequired = true };
    var outputOption = new Option<DirectoryInfo>(
        ["--output", "-o"],
        () => new DirectoryInfo("ner-reports"),
        "Directory for the JSON and Markdown reports.");
    var splitOption = new Option<string>(
        ["--split", "-s"],
        () => "all",
        "Article split to evaluate: dev, test, unassigned or all.");
    splitOption.FromAmong("dev", "test", "unassigned", "all");
    var modeOption = new Option<string>(
        "--mode",
        () => "gold",
        "gold resolves the annotated surfaces; end-to-end resolves only exactly recognized spans.");
    modeOption.FromAmong("gold", "end-to-end");
    var modelOption = new Option<string?>(
        ["--model-directory", "-m"],
        "Model directory, required for end-to-end.");
    var nameOption = new Option<string>("--name", () => "resolution", "Report file name prefix.");

    var command = new Command(
        "evaluate-resolution",
        "Resolves labeled mentions with the production resolver and reports link accuracy.")
    {
        corpusOption,
        outputOption,
        splitOption,
        modeOption,
        modelOption,
        nameOption
    };

    command.SetHandler(
        (FileInfo corpus, DirectoryInfo output, string split, string mode, string? modelDirectory, string name) =>
        {
            var document = CorpusFile.Load(corpus.FullName);
            var articles = document.Articles
                .Where(article => split == "all" ? article.Split != "unassigned" : article.Split == split)
                .ToList();
            if (articles.Count == 0)
            {
                throw new InvalidOperationException($"The corpus has no articles in split '{split}'.");
            }

            var catalog = Agitprop.Data.EntityCatalog.All;
            ResolutionReport report;
            if (mode == "gold")
            {
                report = ResolutionEvaluator.EvaluateGold(
                    document, articles, corpus.FullName, split, catalog);
            }
            else
            {
                var configuration = new ConfigurationBuilder()
                    .AddInMemoryCollection(modelDirectory is null
                        ? new Dictionary<string, string?>()
                        : new Dictionary<string, string?> { ["NLP:ModelDirectory"] = modelDirectory })
                    .Build();
                using var recognizer = new NamedEntityRecognizer(
                    NullLogger<NamedEntityRecognizer>.Instance, configuration);
                var recognized = articles.ToDictionary(
                    article => article.Id,
                    article => (IReadOnlyList<NamedEntitySpan>)recognizer.AnalyzeSpans(article.Text));
                report = ResolutionEvaluator.EvaluateEndToEnd(
                    document, articles, recognized, corpus.FullName, split, catalog);
            }

            Directory.CreateDirectory(output.FullName);
            var baseName = $"ner-{name}-{split}-{mode}";
            var jsonPath = Path.Combine(output.FullName, baseName + ".json");
            var markdownPath = Path.Combine(output.FullName, baseName + ".md");
            ResolutionReportWriter.WriteJson(report, jsonPath);
            ResolutionReportWriter.WriteMarkdown(report, markdownPath);

            Console.WriteLine(
                $"Mode: {report.Mode}; labeled {report.LabeledMentions}/{report.TotalMentions} mentions "
                + $"(coverage {report.Coverage:0.0%})");
            Console.WriteLine($"Accuracy: {report.Accuracy:0.000} ({report.Correct}/{report.LabeledMentions})");
            foreach (var outcome in Enum.GetValues<ResolutionOutcome>()
                .Where(outcome => outcome != ResolutionOutcome.Correct))
            {
                var count = report.Results.Count(result => result.Outcome == outcome);
                if (count > 0)
                {
                    Console.WriteLine($"  {outcome}: {count}");
                }
            }

            foreach (var warning in report.Warnings)
            {
                Console.WriteLine($"warning: {warning}");
            }

            Console.WriteLine($"Reports: {jsonPath} | {markdownPath}");
        },
        corpusOption,
        outputOption,
        splitOption,
        modeOption,
        modelOption,
        nameOption);

    return command;
}

static Command CreateLabelCandidatesCommand()
{
    var corpusOption = new Option<FileInfo>(["--corpus", "-c"], "Corpus JSON file.") { IsRequired = true };
    var outputOption = new Option<FileInfo>(["--output", "-o"], "TSV file to write.") { IsRequired = true };
    var splitOption = new Option<string>(
        ["--split", "-s"],
        () => "all",
        "Article split: dev, test, unassigned or all.");
    splitOption.FromAmong("dev", "test", "unassigned", "all");

    var command = new Command(
        "label-candidates",
        "Writes one TSV row per distinct surface+type with the resolver's current suggestion.")
    {
        corpusOption,
        outputOption,
        splitOption
    };

    command.SetHandler((FileInfo corpus, FileInfo output, string split) =>
    {
        var document = CorpusFile.Load(corpus.FullName);
        var articles = document.Articles
            .Where(article => split == "all" ? article.Split != "unassigned" : article.Split == split)
            .ToList();

        var index = ResolutionEvaluator.BuildIndex(Agitprop.Data.EntityCatalog.All);
        var rows = articles
            .SelectMany(article => article.Entities.Select(annotation => new
            {
                ArticleId = article.Id,
                Surface = article.Text[annotation.Start..annotation.End],
                annotation.Type
            }))
            .GroupBy(candidate => (Surface: candidate.Surface, candidate.Type))
            .Select(group =>
            {
                var first = group.First();
                var resolution = Agitprop.Data.EntityResolver.Resolve(
                    new Agitprop.Core.NamedEntity { Name = first.Surface, Type = first.Type }, index);
                var suggestion = resolution.Kind switch
                {
                    Agitprop.Data.EntityResolutionKind.Existing =>
                        $"{resolution.CanonicalName}|{index.GetType(resolution.EntityId!.Value)}",
                    Agitprop.Data.EntityResolutionKind.Create => CorpusAnnotation.NewEntity,
                    _ => CorpusAnnotation.RejectedEntity
                };
                return new
                {
                    first.Surface,
                    first.Type,
                    Mentions = group.Count(),
                    Suggestion = suggestion,
                    Flags = $"{(resolution.TypeConflict ? "type-conflict " : "")}"
                        + $"{(resolution.AliasAmbiguous ? "ambiguous" : "")}".Trim()
                };
            })
            .OrderByDescending(row => row.Mentions)
            .ThenBy(row => row.Surface, StringComparer.Ordinal)
            .ToList();

        var builder = new System.Text.StringBuilder();
        builder.AppendLine("surface\ttype\tmentions\tsuggestion\tflags");
        foreach (var row in rows)
        {
            builder.AppendLine(
                $"{row.Surface}\t{row.Type}\t{row.Mentions}\t{row.Suggestion}\t{row.Flags}");
        }

        output.Directory?.Create();
        File.WriteAllText(output.FullName, builder.ToString());
        Console.WriteLine($"Wrote {rows.Count} surface+type candidates to {output.FullName}");
    }, corpusOption, outputOption, splitOption);

    return command;
}

static Command CreateModelInfoCommand(){
    var modelOption = new Option<string?>(
        ["--model-directory", "-m"],
        "Directory with model.onnx. Defaults to the service default.");

    var command = new Command(
        "model-info",
        "Prints the ONNX input/output tensor shapes the model declares.")
    {
        modelOption
    };

    command.SetHandler((string? modelDirectory) =>
    {
        var directory = modelDirectory ?? Path.Combine(AppContext.BaseDirectory, "ner-model");
        Console.WriteLine(ModelInspector.Describe(Path.Combine(directory, "model.onnx")));
    }, modelOption);

    return command;
}

static Command CreateTokenizeCommand()
{
    var textOption = new Option<FileInfo>(["--text", "-t"], "UTF-8 text file to tokenize.") { IsRequired = true };
    var outputOption = new Option<FileInfo>(["--output", "-o"], "JSON file with the word and piece tokenization.") { IsRequired = true };
    var modelOption = new Option<string?>(
        ["--model-directory", "-m"],
        "Directory with tokenizer.json. Defaults to the service default.");

    var command = new Command(
        "tokenize",
        "Writes the recognizer's own word/piece tokenization for reference comparison.")
    {
        textOption,
        outputOption,
        modelOption
    };

    command.SetHandler((FileInfo text, FileInfo output, string? modelDirectory) =>
    {
        var directory = modelDirectory ?? Path.Combine(AppContext.BaseDirectory, "ner-model");
        var content = File.ReadAllText(text.FullName);
        var tokenizer = NerTokenizer.Load(Path.Combine(directory, "tokenizer.json"));
        var words = tokenizer.Tokenize(content);

        output.Directory?.Create();
        File.WriteAllText(
            output.FullName,
            TokenizationDump.Serialize(
                content, words, tokenizer.ClassificationTokenId, tokenizer.SeparatorTokenId));

        Console.WriteLine($"Wrote {words.Count} words ({words.Sum(word => word.PieceIds.Length)} pieces) to {output.FullName}");
    }, textOption, outputOption, modelOption);

    return command;
}
