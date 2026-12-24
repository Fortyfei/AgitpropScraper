using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Agitprop.Scraper.NLPService;

public static class NerModelIdentity
{
    public const string Repository = "https://huggingface.co/foltin/nerkor-hubert-hungarian-onnx";
    public const string Revision = "ca25da5ba270fa7f626d2291fc9bdae452d9ef64";
    public const string ModelSha256 = "3c8c8dd3f2d53fd7e39e331b14aeacac3fbc32f65956781c9be77662bca06b0a";
}

internal sealed record NerModelManifest(
    string Source,
    string Revision,
    IReadOnlyDictionary<string, string> AssetSha256)
{
    private static readonly string[] RequiredAssets =
    [
        "model.onnx",
        "tokenizer.json",
        "config.json"
    ];

    internal static NerModelManifest Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var source = ReadRequiredString(root, "source");
        var revision = ReadRequiredString(root, "revision");
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The NER model manifest must contain an 'assets' object.");
        }

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var asset in RequiredAssets)
        {
            if (!assets.TryGetProperty(asset, out var hashElement)
                || hashElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException(
                    $"The NER model manifest is missing the SHA-256 hash for '{asset}'.");
            }

            var hash = hashElement.GetString()!;
            if (hash.Length != 64 || hash.Any(character => !Uri.IsHexDigit(character)))
            {
                throw new InvalidDataException(
                    $"The NER model manifest has an invalid SHA-256 hash for '{asset}'.");
            }

            hashes.Add(asset, hash);
        }

        return new NerModelManifest(source, revision, hashes);
    }

    private static string ReadRequiredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new InvalidDataException(
                $"The NER model manifest must contain a nonempty '{propertyName}'.");
        }

        return property.GetString()!;
    }
}

/// <summary>
/// Downloads and SHA-256-verifies the pinned Hungarian NER model assets from Hugging Face on
/// first use, so no separate provisioning script or CI step is required. Files already present
/// on disk are reused as-is (only their checksum is verified).
/// </summary>
internal static class NerModelProvisioner
{
    private const string Revision = NerModelIdentity.Revision;
    private const string RepositoryBaseUrl =
        $"https://huggingface.co/foltin/nerkor-hubert-hungarian-onnx/resolve/{Revision}";

    private static readonly IReadOnlyDictionary<string, string> AssetChecksums =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["model.onnx"] = NerModelIdentity.ModelSha256,
            ["tokenizer.json"] = "464f917e97aa6f96a10af4f9f17351b4fb4ba0986270982caf864f8e50690d2d",
            ["config.json"] = "b9aaf13a05a9799bff07fb12375f331f063309c1df1ac1dd6fcba4449ac321c4",
        };

    private static readonly Lazy<HttpClient> HttpClientFactory = new(() => new HttpClient
    {
        Timeout = TimeSpan.FromMinutes(10)
    });

    internal static void EnsureAssets(string directory, ILogger logger)
    {
        Directory.CreateDirectory(directory);

        foreach (var (fileName, expectedHash) in AssetChecksums)
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
            {
                logger.LogInformation("Downloading Hungarian NER model asset '{FileName}'...", fileName);
                Download(fileName, path);
            }

            var actualHash = ComputeSha256(path);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"SHA-256 validation failed for '{path}': expected {expectedHash}, got {actualHash}. " +
                    "Delete the file to allow it to be re-downloaded.");
            }
        }

        logger.LogInformation("Hungarian NER model assets are verified in '{Directory}'.", directory);
    }

    internal static void EnsureLocalAssets(
        string directory,
        NerModelManifest manifest,
        ILogger logger)
    {
        foreach (var (fileName, expectedHash) in manifest.AssetSha256)
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"The local NER model asset '{fileName}' required by the manifest was not found.",
                    path);
            }

            var actualHash = ComputeSha256(path);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"SHA-256 validation failed for local NER model asset '{path}': "
                    + $"expected {expectedHash}, got {actualHash}.");
            }
        }

        logger.LogInformation(
            "Local NER model assets from {Source} at revision {Revision} are verified in '{Directory}'.",
            manifest.Source,
            manifest.Revision,
            directory);
    }

    private static void Download(string fileName, string destinationPath)
    {
        var temporaryPath = destinationPath + ".download";
        try
        {
            using var response = HttpClientFactory.Value
                .GetAsync($"{RepositoryBaseUrl}/{fileName}", HttpCompletionOption.ResponseHeadersRead)
                .GetAwaiter()
                .GetResult();
            response.EnsureSuccessStatusCode();

            using (var destination = File.Create(temporaryPath))
            using (var source = response.Content.ReadAsStream())
            {
                source.CopyTo(destination);
            }

            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
