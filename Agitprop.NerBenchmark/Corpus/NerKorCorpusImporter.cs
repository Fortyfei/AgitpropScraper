using System.Security.Cryptography;
using System.Text;

namespace Agitprop.NerBenchmark.Corpus;

public static class NerKorCorpusImporter
{
    public const string SourceName = "NYTK-NerKor";
    public const string SourceUrl = "https://github.com/nytud/NYTK-NerKor";
    public const string Revision = "7c9c5b5f1f3ec7f94e724e0b92f3afa8eb262d00";
    public const string License = "CC-BY-SA-4.0";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static CorpusDocument Import(string repositoryRoot, string split)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var sourceSplit = split switch
        {
            "dev" => "devel",
            "test" => "test",
            _ => throw new ArgumentException("NYTK-NerKor split must be 'dev' or 'test'.", nameof(split))
        };

        var splitDirectory = Path.Combine(Path.GetFullPath(repositoryRoot), "data", sourceSplit);
        if (!Directory.Exists(splitDirectory))
        {
            throw new DirectoryNotFoundException(
                $"NYTK-NerKor split directory was not found: '{splitDirectory}'.");
        }

        var files = Directory.GetFiles(splitDirectory, "*.conllup", SearchOption.AllDirectories)
            .OrderBy(path => NormalizePath(Path.GetRelativePath(splitDirectory, path)), StringComparer.Ordinal)
            .ToList();
        if (files.Count == 0)
        {
            throw new InvalidDataException($"No .conllup files were found in NYTK-NerKor split '{sourceSplit}'.");
        }

        using var sourceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var articles = new List<CorpusArticle>(files.Count);
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            var relativePath = NormalizePath(Path.GetRelativePath(splitDirectory, file));
            sourceHash.AppendData(Encoding.UTF8.GetBytes(relativePath));
            sourceHash.AppendData([0]);
            sourceHash.AppendData(bytes);
            sourceHash.AppendData([0]);

            string content;
            try
            {
                content = StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
            }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidDataException($"'{relativePath}' is not valid UTF-8.", exception);
            }

            var segments = relativePath.Split('/');
            if (segments.Length < 2)
            {
                throw new InvalidDataException(
                    $"'{relativePath}' is not grouped under an NYTK-NerKor genre directory.");
            }

            var articleId = relativePath[..^Path.GetExtension(relativePath).Length];
            articles.Add(ParseFile(content, articleId, $"{SourceName}/{segments[0]}", split, relativePath));
        }

        var document = new CorpusDocument
        {
            CorpusVersion = $"nytk-nerkor-{Revision[..12]}-{split}-v1",
            CreatedOn = "2023-09-20",
            Provenance = new CorpusProvenance
            {
                Source = SourceName,
                SourceUrl = SourceUrl,
                Revision = Revision,
                License = License,
                Split = sourceSplit,
                FileCount = files.Count,
                SourceSha256 = Convert.ToHexString(sourceHash.GetHashAndReset()).ToLowerInvariant()
            },
            Articles = articles
        };

        CorpusFile.Validate(document, $"NYTK-NerKor {sourceSplit}");
        return document;
    }

    private static CorpusArticle ParseFile(
        string content,
        string articleId,
        string source,
        string split,
        string origin)
    {
        string[]? columns = null;
        var formIndex = -1;
        var nerIndex = -1;
        var xposIndex = -1;
        var text = new StringBuilder(content.Length);
        var entities = new List<CorpusAnnotation>();
        var activeType = (string?)null;
        var activeStart = 0;
        var activeEnd = 0;
        var previousForm = (string?)null;
        var previousXpos = (string?)null;
        var sawToken = false;

        void CloseEntity()
        {
            if (activeType is null)
            {
                return;
            }

            entities.Add(new CorpusAnnotation { Start = activeStart, End = activeEnd, Type = activeType });
            activeType = null;
        }

        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            var lineNumber = lineIndex + 1;
            if (line.Length == 0)
            {
                CloseEntity();
                previousForm = null;
                previousXpos = null;
                continue;
            }

            if (line.StartsWith("# global.columns = ", StringComparison.Ordinal))
            {
                if (columns is not null || sawToken)
                {
                    throw InvalidRow(origin, lineNumber, "unexpected or duplicate global.columns header");
                }

                columns = line["# global.columns = ".Length..]
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length == 0 || columns.Distinct(StringComparer.Ordinal).Count() != columns.Length)
                {
                    throw InvalidRow(origin, lineNumber, "global.columns is empty or contains duplicate columns");
                }

                formIndex = Array.IndexOf(columns, "FORM");
                nerIndex = Array.IndexOf(columns, "CONLL:NER");
                xposIndex = Array.IndexOf(columns, "XPOS");
                if (formIndex < 0 || nerIndex < 0)
                {
                    throw InvalidRow(origin, lineNumber, "global.columns must include FORM and CONLL:NER");
                }

                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            if (columns is null)
            {
                throw InvalidRow(origin, lineNumber, "token row appears before global.columns");
            }

            var fields = line.Split('\t');
            if (fields.Length != columns.Length)
            {
                throw InvalidRow(
                    origin,
                    lineNumber,
                    $"expected {columns.Length} tab-separated fields, found {fields.Length}");
            }

            var form = fields[formIndex];
            var xpos = xposIndex < 0 ? "" : fields[xposIndex];
            if (form.Length == 0)
            {
                throw InvalidRow(origin, lineNumber, "FORM must not be empty");
            }

            if (text.Length > 0 && (previousForm is null
                || ShouldSeparate(previousForm, previousXpos, form, xpos)))
            {
                text.Append(' ');
            }

            var tokenStart = text.Length;
            text.Append(form);
            var tokenEnd = text.Length;
            sawToken = true;

            var tag = fields[nerIndex];
            if (tag == "O")
            {
                CloseEntity();
            }
            else if (tag.Length > 2 && (tag.StartsWith("B-", StringComparison.Ordinal)
                || tag.StartsWith("I-", StringComparison.Ordinal)))
            {
                var type = tag[2..];
                if (!CorpusSchema.EntityTypes.Contains(type, StringComparer.Ordinal))
                {
                    throw InvalidRow(origin, lineNumber, $"unsupported NER tag '{tag}'");
                }

                if (tag[0] == 'B')
                {
                    CloseEntity();
                    activeType = type;
                    activeStart = tokenStart;
                    activeEnd = tokenEnd;
                }
                else
                {
                    if (activeType is null || !string.Equals(activeType, type, StringComparison.Ordinal))
                    {
                        throw InvalidRow(origin, lineNumber, $"invalid IOB2 transition '{tag}'");
                    }

                    activeEnd = tokenEnd;
                }
            }
            else
            {
                throw InvalidRow(origin, lineNumber, $"unsupported NER tag '{tag}'");
            }

            previousForm = form;
            previousXpos = xpos;
        }

        CloseEntity();
        if (!sawToken || text.Length == 0)
        {
            throw new CorpusValidationException($"{origin}: no token rows were found.");
        }

        return new CorpusArticle
        {
            Id = articleId,
            Source = source,
            Split = split,
            Text = text.ToString(),
            Entities = entities
        };
    }

    private static bool ShouldSeparate(string previous, string? previousXpos, string current, string currentXpos)
    {
        if (IsOpeningPunctuation(previous)
            || previous.EndsWith('-')
            || previous.EndsWith('\u2011')
            || IsHyphen(previousXpos)
            || IsHyphen(currentXpos))
        {
            return false;
        }

        return !IsClosingPunctuation(current);
    }

    private static bool IsHyphen(string? xpos) =>
        xpos?.Contains("Hyph:Hyph", StringComparison.Ordinal) == true;

    private static bool IsOpeningPunctuation(string value) =>
        value is "(" or "[" or "{" or "\u201e" or "\u2018" or "\u00ab";

    private static bool IsClosingPunctuation(string value) =>
        value is "," or "." or ";" or ":" or "!" or "?" or ")" or "]" or "}"
            or "\u00bb" or "\u201c" or "\u201d" or "\u2019" or "%" or "\u2030" or "\u2026";

    private static CorpusValidationException InvalidRow(string origin, int lineNumber, string message) =>
        new($"{origin}:{lineNumber}: {message}.");

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
