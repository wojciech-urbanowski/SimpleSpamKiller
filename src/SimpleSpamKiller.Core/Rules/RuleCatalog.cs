using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>
/// Katalog definicji reguł wbudowanych w program (ARCHITEKTURA.md, „Katalog startowy”). Identyfikatorów nie zmieniaj –
/// odwołują się do nich instancje w chmurze; nowa definicja = nowy identyfikator.
/// </summary>
public static class RuleCatalog
{
    public static IReadOnlyList<RuleDefinition> Default { get; } =
    [
        new MessageRuleDefinition(
            "sender-address-in",
            "Adres nadawcy jest jednym z [adresy]",
            "Pełny adres nadawcy (z nagłówka From) równa się jednemu z adresów z listy; wielkość liter bez znaczenia.",
            [new RuleParameter("addresses", "Adresy", ParameterKind.AddressList)],
            values =>
            {
                var addresses = values.List("addresses");
                return message => TextMatch.AnySender(message, s => addresses.Any(a => TextMatch.AddressEquals(s.Address, a)));
            }),

        new MessageRuleDefinition(
            "sender-domain-in",
            "Adres nadawcy jest w domenie [domeny]",
            "Adres nadawcy jest w jednej z domen z listy albo w jej poddomenie (np. przyklad.pl obejmuje też news.przyklad.pl).",
            [new RuleParameter("domains", "Domeny", ParameterKind.DomainList)],
            values =>
            {
                var domains = values.List("domains");
                return message => TextMatch.AnySender(message, s => domains.Any(d => TextMatch.InDomain(s.Address, d)));
            }),

        new MessageRuleDefinition(
            "sender-contains",
            "Nadawca zawiera [tekst]",
            "Nadawca w postaci „Nazwa <adres>” zawiera tekst – pasuje więc fragment nazwy, fragment adresu albo np. „<adres>”.",
            [new RuleParameter("text", "Tekst", ParameterKind.Text)],
            values =>
            {
                var text = values.Text("text");
                return message => TextMatch.AnySender(message, s => TextMatch.Contains(s.ToString(), text));
            }),

        new MessageRuleDefinition(
            "sender-name-ends-with",
            "Nadawca [adres], a jego nazwa kończy się na [tekst]",
            "Adres nadawcy równa się podanemu, a wyświetlana nazwa nadawcy kończy się tekstem (np. reklamy o2: o2@o2.pl i „ /o2”).",
            [new RuleParameter("address", "Adres", ParameterKind.Address), new RuleParameter("text", "Koniec nazwy", ParameterKind.Text)],
            values =>
            {
                var address = values.Text("address");
                var text = values.Text("text");
                return message => TextMatch.AnySender(message, s => TextMatch.AddressEquals(s.Address, address) && TextMatch.EndsWith(s.Name, text));
            }),

        new MessageRuleDefinition(
            "subject-ends-with",
            "Temat kończy się na [tekst]",
            "Temat (bez końcowych spacji) kończy się tekstem; spacje na początku tekstu się liczą.",
            [new RuleParameter("text", "Tekst", ParameterKind.Text)],
            values =>
            {
                var text = values.Text("text");
                return message => TextMatch.EndsWith(message.Subject, text);
            }),

        new MessageRuleDefinition(
            "subject-contains",
            "Temat zawiera [tekst]",
            "Temat zawiera tekst.",
            [new RuleParameter("text", "Tekst", ParameterKind.Text)],
            values =>
            {
                var text = values.Text("text");
                return message => TextMatch.Contains(message.Subject, text);
            }),

        new MessageRuleDefinition(
            "sender-and-body-contains-any",
            "Nadawca zawiera [tekst], a treść zawiera którykolwiek z [teksty]",
            "Najpierw nadawca (jak w „Nadawca zawiera”); tylko wtedy pobierana jest treść (zwykły tekst i HTML) i szukany w niej " +
            "którykolwiek tekst z listy – np. fałszywe wiadomości OLX z linkami skracaczy.",
            [new RuleParameter("sender", "Nadawca zawiera", ParameterKind.Text), new RuleParameter("fragments", "Treść zawiera", ParameterKind.TextList)],
            values =>
            {
                var sender = values.Text("sender");
                var fragments = values.List("fragments");
                return async (message, cancellationToken) =>
                {
                    if (!TextMatch.AnySender(message, s => TextMatch.Contains(s.ToString(), sender)))
                        return false;
                    var body = await message.GetBodyTextAsync(cancellationToken).ConfigureAwait(false);
                    return fragments.Any(f => TextMatch.Contains(body, f));
                };
            }),

        new MarkOldReadDefinition(),
    ];

    public static RuleDefinition? Find(string id) => Default.FirstOrDefault(d => d.Id == id);
}

/// <summary>Definicja reguły wiadomości (akcja: przeniesienie do spamu) złożona z funkcji dopasowania.</summary>
internal sealed class MessageRuleDefinition : RuleDefinition
{
    private readonly Func<RuleParameterValues, Func<IMessageView, CancellationToken, ValueTask<bool>>> _compile;

    public MessageRuleDefinition(
        string id,
        string name,
        string description,
        IReadOnlyList<RuleParameter> parameters,
        Func<RuleParameterValues, Func<IMessageView, bool>> compile)
        : this(id, name, description, parameters, values =>
        {
            var match = compile(values);
            return (message, _) => ValueTask.FromResult(match(message));
        })
    {
    }

    public MessageRuleDefinition(
        string id,
        string name,
        string description,
        IReadOnlyList<RuleParameter> parameters,
        Func<RuleParameterValues, Func<IMessageView, CancellationToken, ValueTask<bool>>> compile)
    {
        Id = id;
        Name = name;
        Description = description;
        Parameters = parameters;
        _compile = compile;
    }

    public override string Id { get; }

    public override string Name { get; }

    public override string Description { get; }

    public override RuleAction Action => RuleAction.MoveToSpam;

    public override IReadOnlyList<RuleParameter> Parameters { get; }

    protected override CompiledRule CompileCore(RuleInstanceConfig instance, RuleParameterValues values) =>
        new MessageRule(instance, this, _compile(values));
}

/// <summary>„Oznacz jako przeczytane nieprzeczytane starsze niż [N] dni” (stary program: 7 dni).</summary>
internal sealed class MarkOldReadDefinition : RuleDefinition
{
    public override string Id => "mark-old-read";

    public override string Name => "Oznacz jako przeczytane nieprzeczytane starsze niż [dni] dni";

    public override string Description =>
        "Nieprzeczytane wiadomości w Odebranych dostarczone wcześniej niż przed podaną liczbą dni dostają flagę „przeczytane”. " +
        "Nic nie jest przenoszone ani usuwane.";

    public override RuleAction Action => RuleAction.MarkRead;

    public override IReadOnlyList<RuleParameter> Parameters { get; } = [new RuleParameter("days", "Dni", ParameterKind.Days)];

    protected override CompiledRule CompileCore(RuleInstanceConfig instance, RuleParameterValues values) =>
        new MarkOldReadRule(instance, this, values.Int("days"));
}
