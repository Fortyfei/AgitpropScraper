using Agitprop.Scraper.NLPService;

namespace Agitprop.UnitTests;

/// <summary>
/// The reference pre-tokenizer (BertPreTokenizer) splits Unicode punctuation and every ASCII
/// punctuation/symbol character, but keeps non-ASCII symbols inside the word. These cases pin that
/// behaviour so the ids stay interchangeable with the reference tokenizer.
/// </summary>
public class NerTokenizerTests
{
    private static readonly NerTokenizer Tokenizer = CreateTokenizer();

    [Test]
    public void Tokenize_SplitsAsciiSymbolsButKeepsNonAsciiSymbolsInTheWord()
    {
        var words = Tokenizer.Tokenize("id=42 2×2 a€b");

        Assert.That(words.Select(word => word.Text),
            Is.EqualTo(new[] { "id", "=", "42", "2×2", "a€b" }));
    }

    [Test]
    public void Tokenize_SplitsUnicodePunctuation()
    {
        var words = Tokenizer.Tokenize("„idézet” – a_b");

        Assert.That(words.Select(word => word.Text),
            Is.EqualTo(new[] { "„", "idézet", "”", "–", "a", "_", "b" }));
    }

    [Test]
    public void Tokenize_KeepsOffsetsOverTheOriginalText()
    {
        const string text = "Kovács Béla (ELTE)";

        var words = Tokenizer.Tokenize(text);

        Assert.Multiple(() =>
        {
            Assert.That(words.Select(word => text[word.Start..word.End]), Is.EqualTo(words.Select(word => word.Text)));
            Assert.That(words.Select(word => word.Text),
                Is.EqualTo(new[] { "Kovács", "Béla", "(", "ELTE", ")" }));
        });
    }

    [Test]
    public void Tokenize_TreatsControlCharactersAsWordBoundaries()
    {
        // The reference normalizer deletes control characters instead, so a soft hyphen joins the
        // two halves. Using it as a boundary keeps offsets stable; that trade-off is documented.
        var words = Tokenizer.Tokenize("alma\u00adfa");

        Assert.That(words.Select(word => word.Text), Is.EqualTo(new[] { "alma", "fa" }));
    }

    [Test]
    public void Tokenize_EmitsContinuationPrefixOnlyAfterTheFirstPiece()
    {
        var words = Tokenizer.Tokenize("Szentendre");

        Assert.That(words.Single().PieceIds.Length, Is.GreaterThan(1));
    }

    [Test]
    public void Tokenize_EmptyTextHasNoWords()
    {
        Assert.That(Tokenizer.Tokenize("   "), Is.Empty);
    }

    internal static NerTokenizer CreateTokenizer() =>
        new(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["[UNK]"] = 1,
                ["[CLS]"] = 2,
                ["[SEP]"] = 3,
                ["id"] = 4,
                ["42"] = 5,
                ["="] = 6,
                ["Kovács"] = 7,
                ["Béla"] = 8,
                ["ELTE"] = 9,
                ["("] = 10,
                [")"] = 11,
                ["alma"] = 12,
                ["fa"] = 13,
                ["Szent"] = 14,
                ["##endre"] = 15,
                ["a"] = 16,
                ["b"] = 17,
                ["_"] = 18,
                ["„"] = 19,
                ["”"] = 20,
                ["–"] = 21,
                ["idézet"] = 22
            },
            "[UNK]",
            "##",
            100);
}
