using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Agitprop.NerBenchmark.Corpus;

public static class SzegedCorpusImporter
{
    public const string SourceName = "Szeged Hungarian NER - Business Newswire";
    public const string SourceUrl = "https://rgai.inf.u-szeged.hu/node/130";
    public const string ArchiveUrl = "https://rgai.inf.u-szeged.hu/sites/rgai.inf.u-szeged.hu/files/business_NER.zip";
    public const string Revision = "Business NER Release 1.0 (2006)";
    public const string License = "University of Szeged Hungarian Named Entity Corpus License 1.0";
    public const string Citation =
        "Gy\u00f6rgy Szarvas, Rich\u00e1rd Farkas, L\u00e1szl\u00f3 Felf\u00f6ldi, Andr\u00e1s Kocsor, J\u00e1nos Csirik: "
        + "Highly accurate Named Entity corpus for Hungarian. LREC 2006.";
    public const string Limitations =
        "Short MTIEco business-newswire articles from 2002 are not representative of contemporary or general-domain Hungarian; MISC is limited to proper nouns. "
        + "The README reports 10,533 ORG phrases, while the archive's IOB1 tags yield 10,529 ORG spans; the four missing boundaries cannot be inferred safely. "
        + "The token file does not preserve original whitespace or article boundaries, so spans refer to deterministically reconstructed text. "
        + "The upstream license disclaims any warranty about third-party rights; raw article text must remain outside this repository.";

    private const string CorpusEntryName = "hun_ner_corpus.txt";
    private const int MaximumArchiveBytes = 16 * 1024 * 1024;
    private const int MaximumEntryBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static CorpusDocument Import(string archivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var archiveBytes = File.ReadAllBytes(archivePath);
        if (archiveBytes.Length == 0 || archiveBytes.Length > MaximumArchiveBytes)
        {
            throw new InvalidDataException("The Szeged corpus archive is empty or exceeds the allowed size.");
        }

        using var archiveStream = new MemoryStream(archiveBytes, writable: false);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
        var corpusBytes = ReadRequiredEntry(archive, CorpusEntryName);
        var readme = DecodeText(ReadRequiredEntry(archive, "readme.txt"), "readme.txt");
        var licenseBytes = ReadRequiredEntry(archive, "License.txt");
        var licenseText = DecodeText(licenseBytes, "License.txt");
        _ = ReadRequiredEntry(archive, "Authors.txt");

        ValidateReadme(readme);
        ValidateLicense(licenseText);

        var article = ParseCorpus(DecodeText(corpusBytes, CorpusEntryName));
        var archiveSha256 = Hash(archiveBytes);
        var sourceSha256 = Hash(corpusBytes);
        var document = new CorpusDocument
        {
            CorpusVersion = $"szeged-business-1.0-{archiveSha256[..12]}",
            CreatedOn = "2006-01-01",
            Provenance = new CorpusProvenance
            {
                Source = SourceName,
                SourceUrl = SourceUrl,
                Revision = Revision,
                License = License,
                Split = "business",
                FileCount = 1,
                SourceSha256 = sourceSha256,
                ArchiveSha256 = archiveSha256,
                LicenseFile = "License.txt",
                LicenseSha256 = Hash(licenseBytes),
                Citation = Citation,
                LicenseText = licenseText,
                Limitations = Limitations
            },
            Articles = [article]
        };

        CorpusFile.Validate(document, "Szeged business corpus");
        return document;
    }

    private static byte[] ReadRequiredEntry(ZipArchive archive, string name)
    {
        var entries = archive.Entries
            .Where(entry => string.Equals(entry.FullName, name, StringComparison.Ordinal))
            .ToArray();
        if (entries.Length != 1)
        {
            throw new InvalidDataException($"The Szeged archive must contain exactly one '{name}' entry.");
        }

        var entry = entries[0];
        if (entry.Length == 0 || entry.Length > MaximumEntryBytes)
        {
            throw new InvalidDataException($"The Szeged archive entry '{name}' is empty or exceeds the allowed size.");
        }

        using var input = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        input.CopyTo(output);
        if (output.Length != entry.Length)
        {
            throw new InvalidDataException($"The Szeged archive entry '{name}' has an inconsistent size.");
        }

        return output.ToArray();
    }

    private static CorpusArticle ParseCorpus(string content)
    {
        var text = new StringBuilder(content.Length);
        var entities = new List<CorpusAnnotation>();
        var activeType = (string?)null;
        var activeStart = 0;
        var activeEnd = 0;
        var previousToken = (string?)null;
        var pendingSentenceBreak = false;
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
            if (string.IsNullOrWhiteSpace(line))
            {
                CloseEntity();
                if (sawToken)
                {
                    pendingSentenceBreak = true;
                    previousToken = null;
                }

                continue;
            }

            var fields = line.Split('\t');
            if (fields.Length != 2)
            {
                throw InvalidRow(lineNumber, "expected exactly two tab-separated fields");
            }

            var token = fields[0].Trim();
            var tag = fields[1];
            if (string.IsNullOrWhiteSpace(token))
            {
                throw InvalidRow(lineNumber, "token must not be empty");
            }

            if (text.Length > 0)
            {
                if (pendingSentenceBreak)
                {
                    text.Append('\n');
                }
                else if (previousToken is not null && ShouldSeparate(previousToken, token))
                {
                    text.Append(' ');
                }
            }

            var tokenStart = text.Length;
            text.Append(token);
            var tokenEnd = text.Length;
            sawToken = true;
            pendingSentenceBreak = false;

            if (tag == "0")
            {
                CloseEntity();
            }
            else if (tag.Length > 2
                && (tag.StartsWith("B-", StringComparison.Ordinal) || tag.StartsWith("I-", StringComparison.Ordinal)))
            {
                var type = tag[2..];
                if (!CorpusSchema.EntityTypes.Contains(type, StringComparer.Ordinal))
                {
                    throw InvalidRow(lineNumber, $"unsupported NER tag '{tag}'");
                }

                if (tag[0] == 'B' || !string.Equals(activeType, type, StringComparison.Ordinal))
                {
                    CloseEntity();
                    activeType = type;
                    activeStart = tokenStart;
                }

                activeEnd = tokenEnd;
            }
            else
            {
                throw InvalidRow(lineNumber, $"unsupported NER tag '{tag}'");
            }

            previousToken = token;
        }

        CloseEntity();
        if (!sawToken || text.Length == 0)
        {
            throw new CorpusValidationException("Szeged business corpus: no token rows were found.");
        }

        return new CorpusArticle
        {
            Id = "business-newswire",
            Source = "SzegedNER/business-newswire",
            Split = "unassigned",
            Text = text.ToString(),
            Entities = entities
        };
    }

    private static bool ShouldSeparate(string previous, string current)
    {
        if (previous is "(" or "[" or "{" or "\u201e" or "\u2018" or "\u00ab"
            || previous.EndsWith('-')
            || previous.EndsWith('\u2011'))
        {
            return false;
        }

        return current is not "," and not "." and not ";" and not ":" and not "!" and not "?"
            and not ")" and not "]" and not "}" and not "\u00bb" and not "\u201c" and not "\u201d"
            and not "\u2019" and not "%" and not "\u2030" and not "\u2026";
    }

    private static void ValidateReadme(string readme)
    {
        if (!readme.Contains("MTIEco", StringComparison.OrdinalIgnoreCase)
            || !readme.Contains("2002", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The Szeged readme does not identify the pinned 2002 MTIEco business corpus.");
        }
    }

    private static void ValidateLicense(string licenseText)
    {
        string[] requiredTerms =
        [
            "Hungarian Named Entity Corpus of Business Newswire Texts",
            "Release 1.0",
            "Copyright 2006 by University of Szeged",
            "Permission to use, copy, modify and distribute this database",
            "THIS DATABASE IS PROVIDED",
            "Highly accurate Named Entity corpus for Hungarian"
        ];
        if (requiredTerms.Any(term => !licenseText.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The Szeged License.txt is missing required license, disclaimer, or citation terms.");
        }
    }

    private static string DecodeText(byte[] bytes, string entryName)
    {
        try
        {
            return StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try
            {
                return Encoding.GetEncoding(
                    1250,
                    EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback).GetString(bytes);
            }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidDataException($"'{entryName}' is neither valid UTF-8 nor Windows-1250.", exception);
            }
        }
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static CorpusValidationException InvalidRow(int lineNumber, string message) =>
        new($"Szeged business corpus:{lineNumber}: {message}.");
}
