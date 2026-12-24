using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Agitprop.NerBenchmark.Corpus;

public static class CorpusSchema
{
    public const string Id = "agitprop.ner-corpus/1";

    public static readonly IReadOnlyList<string> EntityTypes = ["PER", "LOC", "ORG", "MISC"];

    public static readonly IReadOnlyList<string> Splits = ["dev", "test", "unassigned"];
}

/// <summary>
/// The evaluation corpus. It is versioned and stored outside this repository; only the format
/// travels with the code.
/// </summary>
public sealed class CorpusDocument
{
    public string Schema { get; set; } = CorpusSchema.Id;
    public string CorpusVersion { get; set; } = "";
    public string CreatedOn { get; set; } = "";
    public List<CorpusArticle> Articles { get; set; } = [];
    public CorpusProvenance? Provenance { get; set; }
}

public sealed class CorpusProvenance
{
    public string Source { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Revision { get; set; } = "";
    public string License { get; set; } = "";
    public string Split { get; set; } = "";
    public int FileCount { get; set; }
    public string SourceSha256 { get; set; } = "";
    public string? ArchiveSha256 { get; set; }
    public string? LicenseFile { get; set; }
    public string? LicenseSha256 { get; set; }
    public string? Citation { get; set; }
    public string? LicenseText { get; set; }
    public string? Limitations { get; set; }
}

public sealed class CorpusArticle
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "";
    public string Split { get; set; } = "unassigned";
    public string? Url { get; set; }
    public string? PublishedAt { get; set; }
    public string Text { get; set; } = "";
    public List<CorpusAnnotation> Entities { get; set; } = [];
}

/// <summary>
/// One annotated entity: character offsets into <see cref="CorpusArticle.Text"/> plus the type.
/// Offsets are exact, so a wrong boundary is a measured error instead of a normalization artifact.
/// <see cref="CanonicalId"/> optionally records which entity the mention really denotes: a catalog
/// entity name, <c>!new</c> for an entity the catalog must not know, or <c>!rejected</c> for a
/// surface the resolver must drop. Text-only annotations stay unlabeled and are skipped by the
/// resolution measurement.
/// </summary>
public sealed class CorpusAnnotation
{
    public const string NewEntity = "!new";
    public const string RejectedEntity = "!rejected";

    public int Start { get; set; }
    public int End { get; set; }
    public string Type { get; set; } = "";
    public string? CanonicalId { get; set; }
}

public sealed class CorpusValidationException(string message) : Exception(message);

public static class CorpusFile
{
    public static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static CorpusDocument Load(string path) => Read(File.ReadAllText(path), path);

    public static CorpusDocument Read(string json, string origin)
    {
        CorpusDocument document;
        try
        {
            document = JsonSerializer.Deserialize<CorpusDocument>(json, JsonOptions)
                ?? throw new CorpusValidationException($"{origin}: the corpus file is empty.");
        }
        catch (JsonException exception)
        {
            throw new CorpusValidationException($"{origin}: invalid JSON ({exception.Message}).");
        }

        Validate(document, origin);
        return document;
    }

    public static void Save(CorpusDocument document, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));

    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static void Validate(CorpusDocument document, string origin = "corpus")
    {
        if (!string.Equals(document.Schema, CorpusSchema.Id, StringComparison.Ordinal))
        {
            throw new CorpusValidationException(
                $"{origin}: unsupported schema '{document.Schema}', expected '{CorpusSchema.Id}'.");
        }

        if (string.IsNullOrWhiteSpace(document.CorpusVersion))
        {
            throw new CorpusValidationException($"{origin}: corpusVersion is required.");
        }

        if (document.Articles.Count == 0)
        {
            throw new CorpusValidationException($"{origin}: the corpus has no articles.");
        }

        if (document.Provenance is { } provenance
            && (string.IsNullOrWhiteSpace(provenance.Source)
                || string.IsNullOrWhiteSpace(provenance.SourceUrl)
                || string.IsNullOrWhiteSpace(provenance.Revision)
                || string.IsNullOrWhiteSpace(provenance.License)
                || string.IsNullOrWhiteSpace(provenance.Split)
                || provenance.FileCount < 1
                || string.IsNullOrWhiteSpace(provenance.SourceSha256)
                || provenance.SourceSha256.Length != 64
                || provenance.SourceSha256.Any(character => !Uri.IsHexDigit(character))
                || (provenance.ArchiveSha256 is not null
                    && (provenance.ArchiveSha256.Length != 64
                        || provenance.ArchiveSha256.Any(character => !Uri.IsHexDigit(character))))
                || (provenance.LicenseSha256 is not null
                    && (provenance.LicenseSha256.Length != 64
                        || provenance.LicenseSha256.Any(character => !Uri.IsHexDigit(character))))))
        {
            throw new CorpusValidationException($"{origin}: corpus provenance is incomplete or invalid.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var article in document.Articles)
        {
            var label = $"{origin}: article '{article.Id}'";
            if (string.IsNullOrWhiteSpace(article.Id) || !ids.Add(article.Id))
            {
                throw new CorpusValidationException($"{origin}: article ids must be non-empty and unique.");
            }

            if (string.IsNullOrWhiteSpace(article.Source))
            {
                throw new CorpusValidationException($"{label} has no source.");
            }

            if (!CorpusSchema.Splits.Contains(article.Split, StringComparer.Ordinal))
            {
                throw new CorpusValidationException($"{label} has unsupported split '{article.Split}'.");
            }

            if (article.Text.Length == 0)
            {
                throw new CorpusValidationException($"{label} has empty text.");
            }

            var previousEnd = -1;
            foreach (var entity in article.Entities.OrderBy(entity => entity.Start).ThenBy(entity => entity.End))
            {
                ValidateAnnotation(article, entity, label);

                if (entity.Start < previousEnd)
                {
                    throw new CorpusValidationException(
                        $"{label} has overlapping annotations at offsets {entity.Start}-{entity.End}.");
                }

                previousEnd = entity.End;
            }
        }
    }

    /// <summary>
    /// Converts a human-editable annotation file (one <c>[[surface|TYPE]]</c> span per entity) to
    /// character offsets with the surrounding text left untouched.
    /// </summary>
    public static CorpusArticle FromMarkup(
        string id,
        string source,
        string split,
        string markup,
        string? url = null,
        string? publishedAt = null)
    {
        var text = new StringBuilder(markup.Length);
        var entities = new List<CorpusAnnotation>();
        var offset = 0;

        while (offset < markup.Length)
        {
            if (string.CompareOrdinal(markup, offset, "[[", 0, 2) == 0)
            {
                var close = markup.IndexOf("]]", offset + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    throw new CorpusValidationException($"{id}: unclosed annotation starting at {offset}.");
                }

                var body = markup[(offset + 2)..close];
                var firstSeparator = body.IndexOf('|');
                var secondSeparator = firstSeparator < 0 ? -1 : body.IndexOf('|', firstSeparator + 1);
                if (firstSeparator <= 0 || firstSeparator == body.Length - 1)
                {
                    throw new CorpusValidationException(
                        $"{id}: annotation '{body}' must be [[surface|TYPE]] or [[surface|TYPE|canonical]].");
                }

                var surface = body[..firstSeparator];
                var typeEnd = secondSeparator < 0 ? body.Length : secondSeparator;
                var type = body[(firstSeparator + 1)..typeEnd];
                // A canonical id is "Name|TYPE", so everything after the second separator is one value.
                var canonical = secondSeparator < 0 ? null : body[(secondSeparator + 1)..];
                if (type.Length == 0 || canonical is { Length: 0 })
                {
                    throw new CorpusValidationException(
                        $"{id}: annotation '{body}' must be [[surface|TYPE]] or [[surface|TYPE|canonical]].");
                }

                var start = text.Length;
                text.Append(surface);
                entities.Add(new CorpusAnnotation
                {
                    Start = start,
                    End = text.Length,
                    Type = type,
                    CanonicalId = canonical
                });
                offset = close + 2;
                continue;
            }

            text.Append(markup[offset]);
            offset++;
        }

        return new CorpusArticle
        {
            Id = id,
            Source = source,
            Split = split,
            Url = url,
            PublishedAt = publishedAt,
            Text = text.ToString(),
            Entities = entities
        };
    }

    /// <summary>
    /// Reverse of <see cref="FromMarkup"/> so an annotator can review exactly the spans that will be
    /// scored.
    /// </summary>
    public static string ToMarkup(CorpusArticle article)
    {
        var builder = new StringBuilder(article.Text.Length + (article.Entities.Count * 10));
        var position = 0;
        foreach (var entity in article.Entities.OrderBy(entity => entity.Start))
        {
            builder.Append(article.Text, position, entity.Start - position);
            builder.Append("[[")
                .Append(article.Text, entity.Start, entity.End - entity.Start)
                .Append('|')
                .Append(entity.Type);
            if (entity.CanonicalId is not null)
            {
                builder.Append('|').Append(entity.CanonicalId);
            }

            builder.Append("]]");
            position = entity.End;
        }

        builder.Append(article.Text, position, article.Text.Length - position);
        return builder.ToString();
    }

    private static void ValidateAnnotation(CorpusArticle article, CorpusAnnotation entity, string label)
    {
        if (!CorpusSchema.EntityTypes.Contains(entity.Type, StringComparer.Ordinal))
        {
            throw new CorpusValidationException(
                $"{label} has unsupported entity type '{entity.Type}' at {entity.Start}-{entity.End}.");
        }

        if (entity.Start < 0 || entity.End > article.Text.Length || entity.Start >= entity.End)
        {
            throw new CorpusValidationException(
                $"{label} has an out-of-range annotation at {entity.Start}-{entity.End}.");
        }

        var surface = article.Text[entity.Start..entity.End];
        if (string.IsNullOrWhiteSpace(surface))
        {
            throw new CorpusValidationException(
                $"{label} has a whitespace-only annotation at {entity.Start}.");
        }

        if (char.IsWhiteSpace(surface[0]) || char.IsWhiteSpace(surface[^1]))
        {
            throw new CorpusValidationException(
                $"{label} annotation '{surface}' at {entity.Start}-{entity.End} has surrounding whitespace.");
        }

        if (entity.CanonicalId is { Length: 0 })
        {
            throw new CorpusValidationException(
                $"{label} annotation '{surface}' has an empty canonical id.");
        }
    }
}
