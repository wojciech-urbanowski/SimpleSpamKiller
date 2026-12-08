using System.Text.Json;

namespace SimpleSpamKiller.Core.Config;

/// <summary>
/// Konfiguracja agenta: pilnowane konta, instancje reguł i ustawienia. Na razie z lokalnego pliku
/// (<see cref="LocalConfigLoader"/>), docelowo z chmury – ten sam model.
/// </summary>
public sealed record AgentConfig(
    IReadOnlyList<AccountConfig> Accounts,
    IReadOnlyList<RuleInstanceConfig> Rules,
    int LookBackDays,
    ReportConfig? Report = null,
    GmailConfig? Gmail = null,
    IReadOnlyList<string>? Problems = null)
{
    /// <summary>Problemy konfiguracji z chmury (np. hasło nadawcy zaszyfrowane dla innego klucza) – trafiają do raportu.</summary>
    public IReadOnlyList<string> ProblemList => Problems ?? [];

    /// <summary>Domyślne okno przeglądu wstecznego (dni).</summary>
    public const int DefaultLookBackDays = 7;
}

/// <summary>Raport dzienny: pora (w strefie <paramref name="TimeZoneId"/>) i odbiorcy.</summary>
public sealed record ReportConfig(TimeOnly Time, string TimeZoneId, IReadOnlyList<string> Recipients)
{
    public static readonly TimeOnly DefaultTime = new(23, 55);

    public const string DefaultTimeZoneId = "Europe/Warsaw";

    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
}

/// <summary>Konto Gmail nadawcy raportu i jego hasło aplikacji (w pamięci; w chmurze tylko szyfrogram).</summary>
public sealed record GmailConfig(string Address, string AppPassword)
{
    /// <summary>Bez hasła – do wypisywania i dzienników.</summary>
    public override string ToString() => Address;
}

/// <summary>Pilnowana skrzynka.</summary>
/// <param name="Address">Adres skrzynki (identyfikuje konto w raporcie i w stanie).</param>
/// <param name="Login">Login IMAP; brak = adres.</param>
/// <param name="Password">Hasło (w pamięci; w chmurze tylko jako szyfrogram – ARCHITEKTURA.md, „Hasła”).</param>
/// <param name="ProviderId">Dostawca z <see cref="MailProviders"/>.</param>
/// <param name="SpamFolder">Folder spamu; brak = folder rozpoznany przez serwer albo z profilu dostawcy.</param>
/// <param name="IntervalMinutes">Odstęp sprawdzania (etap 2).</param>
/// <param name="UseIdle">IMAP IDLE (etap 2).</param>
/// <param name="Enabled">Wyłączone konto agent pomija.</param>
/// <param name="PasswordProblem">Hasła nie da się użyć (brak, inny klucz agenta) – konto nie jest sprawdzane, problem w raporcie.</param>
public sealed record AccountConfig(
    string Address,
    string? Login,
    string Password,
    string ProviderId,
    string? SpamFolder = null,
    int IntervalMinutes = AccountConfig.DefaultIntervalMinutes,
    bool UseIdle = false,
    bool Enabled = true,
    string? PasswordProblem = null)
{
    /// <summary>Domyślny odstęp sprawdzania skrzynki (min).</summary>
    public const int DefaultIntervalMinutes = 2;

    public string EffectiveLogin => string.IsNullOrWhiteSpace(Login) ? Address : Login;

    /// <summary>Bez hasła – do wypisywania i dzienników.</summary>
    public override string ToString() => $"{Address} ({ProviderId})";
}

/// <summary>Tryb instancji reguły.</summary>
public enum RuleMode
{
    /// <summary>Akcja jest wykonywana.</summary>
    Active,

    /// <summary>Dopasowanie trafia tylko do wyniku i raportu („byłoby wycięte”).</summary>
    Test,

    /// <summary>Reguła nie działa.</summary>
    Off,
}

/// <summary>Instancja reguły: definicja z katalogu i wartości jej parametrów.</summary>
/// <param name="Id">Stały identyfikator instancji (z panelu albo pliku).</param>
/// <param name="DefinitionId">Identyfikator definicji z <see cref="Rules.RuleCatalog"/>.</param>
/// <param name="Name">Nazwa widoczna w raporcie.</param>
/// <param name="Parameters">Wartości parametrów (tekst, lista tekstów, liczba) – sprawdza je definicja.</param>
public sealed record RuleInstanceConfig(
    string Id,
    string DefinitionId,
    string Name,
    RuleMode Mode,
    IReadOnlyDictionary<string, JsonElement> Parameters);
