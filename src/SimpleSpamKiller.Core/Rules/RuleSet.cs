using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>Instancja reguły, której nie da się użyć (nieznana definicja, błędne parametry) – trafia do raportu.</summary>
public sealed record RuleProblem(string RuleId, string RuleName, string Message);

/// <summary>
/// Reguły gotowe do sprawdzania: aktywne i próbne, w kolejności z konfiguracji. Wyłączone są pomijane, a błędne trafiają
/// do <see cref="Problems"/> – jedna zła instancja nie zatrzymuje pozostałych.
/// </summary>
public sealed class RuleSet
{
    private RuleSet(IReadOnlyList<CompiledRule> rules, IReadOnlyList<RuleProblem> problems)
    {
        Rules = rules;
        Problems = problems;
        ActiveMessageRules = rules.OfType<MessageRule>().Where(r => r.Mode == RuleMode.Active).ToList();
        TestMessageRules = rules.OfType<MessageRule>().Where(r => r.Mode == RuleMode.Test).ToList();
        MarkOldReadRules = rules.OfType<MarkOldReadRule>().ToList();
    }

    public IReadOnlyList<CompiledRule> Rules { get; }

    public IReadOnlyList<RuleProblem> Problems { get; }

    public IReadOnlyList<MessageRule> ActiveMessageRules { get; }

    public IReadOnlyList<MessageRule> TestMessageRules { get; }

    /// <summary>Aktywne i próbne reguły „oznacz stare jako przeczytane”.</summary>
    public IReadOnlyList<MarkOldReadRule> MarkOldReadRules { get; }

    public static RuleSet Compile(IEnumerable<RuleInstanceConfig> instances, IReadOnlyList<RuleDefinition>? catalog = null)
    {
        catalog ??= RuleCatalog.Default;
        var rules = new List<CompiledRule>();
        var problems = new List<RuleProblem>();
        foreach (var instance in instances)
        {
            if (instance.Mode == RuleMode.Off)
                continue;
            var definition = catalog.FirstOrDefault(d => d.Id == instance.DefinitionId);
            if (definition is null)
            {
                problems.Add(new RuleProblem(instance.Id, instance.Name, $"Reguła „{instance.Name}”: nieznana definicja „{instance.DefinitionId}”."));
                continue;
            }

            try
            {
                rules.Add(definition.Compile(instance));
            }
            catch (RuleConfigException e)
            {
                problems.Add(new RuleProblem(instance.Id, instance.Name, e.Message));
            }
        }

        return new RuleSet(rules, problems);
    }
}
