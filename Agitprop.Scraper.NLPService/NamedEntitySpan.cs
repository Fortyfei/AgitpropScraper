namespace Agitprop.Scraper.NLPService;

/// <summary>
/// One recognized entity occurrence with its character offsets in the analyzed text. Raw spans keep
/// repeated names and the original surface form, so evaluation can compare them with annotations;
/// the public <c>NamedEntityCollection</c> stays deduplicated.
/// </summary>
internal readonly record struct NamedEntitySpan(int Start, int End, string Text, string Type);
