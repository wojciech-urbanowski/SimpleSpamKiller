using System.Text.Json;
using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>Rodzaj parametru – decyduje o walidacji i o polu formularza w panelu.</summary>
public enum ParameterKind
{
    /// <summary>Niepusty tekst; spacje na brzegach się liczą.</summary>
    Text,

    /// <summary>Lista niepustych tekstów (w panelu: jeden na wiersz).</summary>
    TextList,

    /// <summary>Lista adresów e-mail.</summary>
    AddressList,

    /// <summary>Lista domen (wolno poprzedzić je znakiem @).</summary>
    DomainList,

    /// <summary>Jeden adres e-mail.</summary>
    Address,

    /// <summary>Liczba dni.</summary>
    Days,
}

/// <summary>Parametr definicji reguły.</summary>
/// <param name="Name">Klucz w <c>parameters</c> instancji.</param>
/// <param name="Label">Etykieta po polsku.</param>
public sealed record RuleParameter(string Name, string Label, ParameterKind Kind);

/// <summary>Sprawdzone i znormalizowane wartości parametrów instancji.</summary>
public sealed class RuleParameterValues
{
    public const int MaxTextLength = 200;
    public const int MaxListItems = 200;
    public const int MinDays = 1;
    public const int MaxDays = 3650;

    private readonly Dictionary<string, object> _values;

    private RuleParameterValues(Dictionary<string, object> values) => _values = values;

    public string Text(string name) => (string)_values[name];

    public IReadOnlyList<string> List(string name) => (IReadOnlyList<string>)_values[name];

    public int Int(string name) => (int)_values[name];

    internal static RuleParameterValues Read(RuleDefinition definition, RuleInstanceConfig instance)
    {
        var where = $"Reguła „{instance.Name}” ({definition.Id})";
        var unknown = instance.Parameters.Keys.Where(k => definition.Parameters.All(p => p.Name != k)).ToList();
        if (unknown.Count > 0)
            throw new RuleConfigException($"{where}: nieznany parametr {string.Join(", ", unknown.Select(k => $"„{k}”"))}.");

        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var parameter in definition.Parameters)
        {
            if (!instance.Parameters.TryGetValue(parameter.Name, out var element) || element.ValueKind == JsonValueKind.Null)
                throw new RuleConfigException($"{where}: brak parametru „{parameter.Label}” ({parameter.Name}).");
            values[parameter.Name] = ReadValue(parameter, element, $"{where}, {parameter.Label}");
        }

        return new RuleParameterValues(values);
    }

    private static object ReadValue(RuleParameter parameter, JsonElement element, string where) => parameter.Kind switch
    {
        ParameterKind.Text => ReadText(element, where),
        ParameterKind.Address => NormalizeAddress(ReadText(element, where), where),
        ParameterKind.TextList => ReadList(element, where).ToList(),
        ParameterKind.AddressList => ReadList(element, where).Select(a => NormalizeAddress(a, where)).Distinct().ToList(),
        ParameterKind.DomainList => ReadList(element, where).Select(d => NormalizeDomain(d, where)).Distinct().ToList(),
        ParameterKind.Days => ReadDays(element, where),
        _ => throw new ArgumentOutOfRangeException(nameof(parameter)),
    };

    private static string ReadText(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new RuleConfigException($"{where}: wartość musi być tekstem.");
        var text = element.GetString()!;
        if (text.Trim().Length == 0)
            throw new RuleConfigException($"{where}: tekst jest pusty.");
        if (text.Length > MaxTextLength)
            throw new RuleConfigException($"{where}: tekst dłuższy niż {MaxTextLength} znaków.");
        return text;
    }

    private static IEnumerable<string> ReadList(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new RuleConfigException($"{where}: wartość musi być listą.");
        var items = element.EnumerateArray().Select(e => ReadText(e, where)).ToList();
        if (items.Count == 0)
            throw new RuleConfigException($"{where}: lista jest pusta.");
        if (items.Count > MaxListItems)
            throw new RuleConfigException($"{where}: lista ma więcej niż {MaxListItems} pozycji.");
        return items;
    }

    private static string NormalizeAddress(string text, string where)
    {
        var address = text.Trim().ToLowerInvariant();
        var at = address.IndexOf('@');
        if (at <= 0 || at != address.LastIndexOf('@') || at == address.Length - 1 || address.Any(char.IsWhiteSpace))
            throw new RuleConfigException($"{where}: „{text}” nie jest adresem e-mail.");
        return address;
    }

    private static string NormalizeDomain(string text, string where)
    {
        var domain = text.Trim().TrimStart('@').TrimEnd('>').ToLowerInvariant();
        if (domain.Length == 0 || domain.Contains('@') || !domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.')
            || domain.Any(char.IsWhiteSpace))
            throw new RuleConfigException($"{where}: „{text}” nie jest domeną (np. przyklad.pl).");
        return domain;
    }

    private static int ReadDays(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var days) || days < MinDays || days > MaxDays)
            throw new RuleConfigException($"{where}: liczba dni musi być od {MinDays} do {MaxDays}.");
        return days;
    }
}
