using System.Text.Json;

namespace SimpleSpamKiller.Core.Config;

/// <summary>Błąd w pliku konfiguracji – komunikat po polsku, bez wartości haseł.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// Konfiguracja z lokalnego pliku JSON (wzór: <c>examples/dev-config.json</c>). Do prób na komputerze, zanim konfiguracja
/// przyjdzie z chmury (etap 3). Plik z prawdziwymi hasłami trzymaj w <c>local/</c> (poza repozytorium).
/// </summary>
public static class LocalConfigLoader
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AgentConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new ConfigException($"Nie ma pliku konfiguracji: {path}");
        return Parse(File.ReadAllText(path));
    }

    public static AgentConfig Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException e)
        {
            // Bez treści pliku w komunikacie – mogą w nim być hasła.
            throw new ConfigException($"Plik konfiguracji nie jest poprawnym JSON (wiersz {e.LineNumber + 1}).");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ConfigException("Plik konfiguracji musi być obiektem JSON.");

            var lookBackDays = root.TryGetProperty("lookBackDays", out var days)
                ? ReadInt(days, "lookBackDays", 1, 365)
                : AgentConfig.DefaultLookBackDays;

            var accounts = ReadArray(root, "accounts").Select((a, i) => ReadAccount(a, $"accounts[{i}]")).ToList();
            var duplicate = accounts.GroupBy(a => a.Address, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
                throw new ConfigException($"Konto {duplicate.Key} występuje więcej niż raz.");

            var rules = ReadArray(root, "rules").Select((r, i) => ReadRule(r, $"rules[{i}]")).ToList();
            var duplicateRule = rules.GroupBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (duplicateRule is not null)
                throw new ConfigException($"Identyfikator reguły „{duplicateRule.Key}” występuje więcej niż raz.");

            var report = root.TryGetProperty("report", out var reportElement) ? ReadReport(reportElement) : null;
            var gmail = root.TryGetProperty("gmail", out var gmailElement) ? ReadGmail(gmailElement) : null;

            return new AgentConfig(accounts, rules, lookBackDays, report, gmail);
        }
    }

    private static ReportConfig ReadReport(JsonElement element)
    {
        const string where = "report";
        RequireObject(element, where);
        var timeText = OptionalString(element, "time", where);
        var time = ReportConfig.DefaultTime;
        if (timeText is not null && !TimeOnly.TryParseExact(timeText, "HH:mm", out time))
            throw new ConfigException($"{where}.time: „{timeText}” – oczekiwano GG:MM, np. 23:55.");

        var timeZone = OptionalString(element, "timeZone", where) ?? ReportConfig.DefaultTimeZoneId;
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
            throw new ConfigException($"{where}.timeZone: nieznana strefa czasowa „{timeZone}” (np. Europe/Warsaw).");

        var recipients = element.TryGetProperty("recipients", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(r => r.ValueKind == JsonValueKind.String ? r.GetString()!.Trim() : string.Empty).ToList()
            : throw new ConfigException($"{where}.recipients: wymagana lista adresów.");
        if (recipients.Count == 0 || recipients.Any(r => !r.Contains('@')))
            throw new ConfigException($"{where}.recipients: lista musi mieć co najmniej jeden adres, każdy z @.");

        return new ReportConfig(time, timeZone, recipients.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static GmailConfig ReadGmail(JsonElement element)
    {
        const string where = "gmail";
        RequireObject(element, where);
        var address = RequireString(element, "address", where).Trim();
        if (!address.Contains('@'))
            throw new ConfigException($"{where}.address: „{address}” nie wygląda na adres e-mail.");
        var password = RequireString(element, "appPassword", where).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (password.Length == 0)
            throw new ConfigException($"{where}.appPassword: hasło aplikacji jest puste.");
        return new GmailConfig(address, password);
    }

    private static IEnumerable<JsonElement> ReadArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var array))
            return [];
        if (array.ValueKind != JsonValueKind.Array)
            throw new ConfigException($"„{name}” musi być tablicą.");
        return array.EnumerateArray().ToList();
    }

    private static AccountConfig ReadAccount(JsonElement element, string where)
    {
        RequireObject(element, where);
        var address = RequireString(element, "address", where).Trim();
        if (!address.Contains('@'))
            throw new ConfigException($"{where}.address: „{address}” nie wygląda na adres e-mail.");
        var provider = RequireString(element, "provider", where).Trim();
        if (MailProviders.Find(provider) is null)
            throw new ConfigException($"{where}.provider: nieznany dostawca „{provider}” (znani: {string.Join(", ", MailProviders.All.Select(p => p.Id))}).");

        var password = RequireString(element, "password", where);
        if (password.Length == 0)
            throw new ConfigException($"{where}.password: hasło jest puste.");

        return new AccountConfig(
            address,
            OptionalString(element, "login", where),
            password,
            provider.ToLowerInvariant(),
            OptionalString(element, "spamFolder", where),
            element.TryGetProperty("intervalMinutes", out var interval)
                ? ReadInt(interval, $"{where}.intervalMinutes", 1, 1440)
                : AccountConfig.DefaultIntervalMinutes,
            element.TryGetProperty("idle", out var idle) && ReadBool(idle, $"{where}.idle"),
            !element.TryGetProperty("enabled", out var enabled) || ReadBool(enabled, $"{where}.enabled"));
    }

    private static RuleInstanceConfig ReadRule(JsonElement element, string where)
    {
        RequireObject(element, where);
        var id = RequireString(element, "id", where).Trim();
        var definition = RequireString(element, "definition", where).Trim();
        var name = OptionalString(element, "name", where) ?? id;
        var modeText = OptionalString(element, "mode", where) ?? "active";
        var mode = modeText.ToLowerInvariant() switch
        {
            "active" => RuleMode.Active,
            "test" => RuleMode.Test,
            "off" => RuleMode.Off,
            _ => throw new ConfigException($"{where}.mode: „{modeText}” – dozwolone: active, test, off."),
        };

        var parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.TryGetProperty("parameters", out var values))
        {
            RequireObject(values, $"{where}.parameters");
            foreach (var property in values.EnumerateObject())
                parameters[property.Name] = property.Value.Clone();
        }

        return new RuleInstanceConfig(id, definition, name, mode, parameters);
    }

    private static void RequireObject(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new ConfigException($"{where} musi być obiektem.");
    }

    private static string RequireString(JsonElement element, string name, string where) =>
        OptionalString(element, name, where) ?? throw new ConfigException($"{where}: brak pola „{name}”.");

    private static string? OptionalString(JsonElement element, string name, string where)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new ConfigException($"{where}.{name} musi być tekstem.");
        return value.GetString();
    }

    private static int ReadInt(JsonElement value, string where, int min, int max)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
            throw new ConfigException($"{where} musi być liczbą całkowitą od {min} do {max}.");
        return number;
    }

    private static bool ReadBool(JsonElement value, string where) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new ConfigException($"{where} musi być true albo false."),
    };
}
