using System.Text.Json;

using Agitprop.Scraper.NLPService;

namespace Agitprop.NerBenchmark.Tokenization;

/// <summary>
/// Dumps the recognizer's own word/piece tokenization so it can be compared with the reference
/// tokenizer that ships next to the model.
/// </summary>
public static class TokenizationDump
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static string Serialize(
        string text,
        IReadOnlyList<TokenizedWord> words,
        int classificationTokenId,
        int separatorTokenId) =>
        JsonSerializer.Serialize(
            new
            {
                Text = text,
                ClassificationTokenId = classificationTokenId,
                SeparatorTokenId = separatorTokenId,
                Words = words.Select(word => new
                {
                    word.Text,
                    word.Start,
                    word.End,
                    word.PieceIds
                })
            },
            JsonOptions);
}
