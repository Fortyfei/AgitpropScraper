using Agitprop.Core;
using Agitprop.Data;
using Agitprop.NerBenchmark.Corpus;
using Agitprop.Scraper.NLPService;

namespace Agitprop.NerBenchmark.Evaluation;

/// <summary>
/// What a human says the mention denotes. <see cref="CanonicalId"/> is a catalog entity name with its
/// type (<c>Magyarország|LOC</c>), or <see cref="CorpusAnnotation.NewEntity"/> /
/// <see cref="CorpusAnnotation.RejectedEntity"/>.
/// </summary>
public sealed record ResolutionExpectation(string CanonicalId);

public enum ResolutionOutcome
{
    /// <summary>Resolved to the expected entity.</summary>
    Correct,

    /// <summary>Resolved to a different existing entity: a wrong link.</summary>
    WrongLink,

    /// <summary>Resolved to an existing entity but the expected result was a new entity.</summary>
    FalseLink,

    /// <summary>Expected the entity to exist but a new one would be created.</summary>
    MissedEntity,

    /// <summary>Expected a rejection but the mention was kept.</summary>
    MissedRejection,

    /// <summary>Rejected although the mention should resolve or create.</summary>
    FalseRejection
}

public sealed record ResolutionCaseResult(
    string ArticleId,
    string Surface,
    string Type,
    string Expectation,
    string Actual,
    ResolutionOutcome Outcome,
    bool TypeConflict,
    bool AliasAmbiguous);

public sealed record ResolutionReport(
    string CorpusPath,
    string CorpusVersion,
    string Split,
    string Mode,
    int CatalogEntities,
    int LabeledMentions,
    int TotalMentions,
    IReadOnlyList<ResolutionCaseResult> Results,
    IReadOnlyList<string> Warnings)
{
    public int Correct => Results.Count(result => result.Outcome == ResolutionOutcome.Correct);

    public double Accuracy => Results.Count == 0 ? 1 : (double)Correct / Results.Count;

    public double Coverage => TotalMentions == 0 ? 0 : (double)LabeledMentions / TotalMentions;
}

/// <summary>
/// Resolves gold surface forms (or the recognizer's own spans) through the production
/// <see cref="EntityResolver"/> and compares the result with the annotated canonical identity.
/// </summary>
public static class ResolutionEvaluator
{
    public static EntityResolutionIndex BuildIndex(IEnumerable<CatalogEntity> catalog)
    {
        var index = new EntityResolutionIndex();
        foreach (var entity in catalog)
        {
            index.AddEntity(entity.Id, entity.Name, EntityNormalizer.Normalize(entity.Name), entity.Type);
            foreach (var alias in entity.Aliases.Append(new CatalogAlias(entity.Name)))
            {
                var normalized = EntityNormalizer.Normalize(alias.Alias);
                if (normalized.Length > 0)
                {
                    index.AddAlias(entity.Id, entity.Name, entity.Type, normalized, entity.Type, alias.Priority);
                }
            }
        }

        return index;
    }

    /// <summary>Resolver only: every labeled gold mention is resolved by its own surface and type.</summary>
    public static ResolutionReport EvaluateGold(
        CorpusDocument document,
        IReadOnlyList<CorpusArticle> articles,
        string corpusPath,
        string split,
        IReadOnlyList<CatalogEntity> catalog)
    {
        var index = BuildIndex(catalog);
        var results = new List<ResolutionCaseResult>();
        var total = 0;

        foreach (var article in articles)
        {
            foreach (var annotation in article.Entities)
            {
                total++;
                if (annotation.CanonicalId is null)
                {
                    continue;
                }

                var surface = article.Text[annotation.Start..annotation.End];
                results.Add(ResolveCase(article.Id, surface, annotation.Type, annotation.CanonicalId, index));
            }
        }

        return BuildReport(corpusPath, document, split, "gold", catalog, results, total);
    }

    /// <summary>
    /// End to end: the recognizer's spans are matched to gold spans; only exact span matches contribute,
    /// so recognition and resolution errors stay separable.
    /// </summary>
    internal static ResolutionReport EvaluateEndToEnd(
        CorpusDocument document,
        IReadOnlyList<CorpusArticle> articles,
        IReadOnlyDictionary<string, IReadOnlyList<NamedEntitySpan>> recognized,
        string corpusPath,
        string split,
        IReadOnlyList<CatalogEntity> catalog)
    {
        var index = BuildIndex(catalog);
        var results = new List<ResolutionCaseResult>();
        var total = 0;

        foreach (var article in articles)
        {
            var spans = recognized.TryGetValue(article.Id, out var value) ? value : [];
            foreach (var annotation in article.Entities)
            {
                if (annotation.CanonicalId is null)
                {
                    continue;
                }

                total++;
                var span = spans.FirstOrDefault(candidate =>
                    candidate.Start == annotation.Start && candidate.End == annotation.End);
                if (span.Text is null)
                {
                    continue;
                }

                results.Add(ResolveCase(article.Id, span.Text, span.Type, annotation.CanonicalId, index));
            }
        }

        return BuildReport(corpusPath, document, split, "end-to-end", catalog, results, total);
    }

    public static ResolutionCaseResult ResolveCase(
        string articleId,
        string surface,
        string type,
        string expectation,
        EntityResolutionIndex index)
    {
        var resolution = EntityResolver.Resolve(new NamedEntity { Name = surface, Type = type }, index);
        var actual = resolution.Kind switch
        {
            EntityResolutionKind.Existing => $"{resolution.CanonicalName}|{index.GetType(resolution.EntityId!.Value)}",
            EntityResolutionKind.Create => CorpusAnnotation.NewEntity,
            _ => CorpusAnnotation.RejectedEntity
        };

        return new ResolutionCaseResult(
            articleId,
            surface,
            type,
            expectation,
            actual,
            Classify(expectation, resolution.Kind, actual),
            resolution.TypeConflict,
            resolution.AliasAmbiguous);
    }

    private static ResolutionOutcome Classify(string expectation, EntityResolutionKind kind, string actual)
    {
        return expectation switch
        {
            CorpusAnnotation.RejectedEntity => kind == EntityResolutionKind.Rejected
                ? ResolutionOutcome.Correct
                : ResolutionOutcome.MissedRejection,
            CorpusAnnotation.NewEntity => kind switch
            {
                EntityResolutionKind.Create => ResolutionOutcome.Correct,
                EntityResolutionKind.Existing => ResolutionOutcome.FalseLink,
                _ => ResolutionOutcome.FalseRejection
            },
            _ => kind switch
            {
                EntityResolutionKind.Existing when string.Equals(actual, expectation, StringComparison.Ordinal) =>
                    ResolutionOutcome.Correct,
                EntityResolutionKind.Existing => ResolutionOutcome.WrongLink,
                EntityResolutionKind.Create => ResolutionOutcome.MissedEntity,
                _ => ResolutionOutcome.FalseRejection
            }
        };
    }

    private static ResolutionReport BuildReport(
        string corpusPath,
        CorpusDocument document,
        string split,
        string mode,
        IReadOnlyList<CatalogEntity> catalog,
        List<ResolutionCaseResult> results,
        int totalMentions)
    {
        var warnings = new List<string>();
        if (results.Count == 0)
        {
            warnings.Add("No labeled mentions in the selected split; nothing to measure.");
        }
        else if (results.Count < 50)
        {
            warnings.Add($"Only {results.Count} labeled mentions; treat the rates as indicative.");
        }

        var uncovered = results.Count(result => result.Outcome != ResolutionOutcome.Correct);
        if (uncovered > 0)
        {
            warnings.Add($"{uncovered} labeled mention(s) did not match the annotation.");
        }

        return new ResolutionReport(
            corpusPath,
            document.CorpusVersion,
            split,
            mode,
            catalog.Count,
            results.Count,
            totalMentions,
            results,
            warnings);
    }
}
