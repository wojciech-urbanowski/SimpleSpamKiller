using System.Text.Json;
using System.Text.Json.Nodes;

namespace SimpleSpamKiller.Core.Cloud;

/// <summary>Rodzaj błędu chmury – decyduje, co agent robi dalej.</summary>
public enum CloudErrorKind
{
    /// <summary>Token nieznany albo odwołany (SQLSTATE 28000) – potrzebna ponowna rejestracja (<c>enroll</c>).</summary>
    Unauthorized,

    /// <summary>Błędne dane albo baza bez funkcji (brak migracji) – ponowienie nic nie da bez zmian.</summary>
    Invalid,

    /// <summary>Brak sieci, przekroczony czas, błąd serwera, projekt uśpiony – można ponowić później.</summary>
    Unavailable,
}

/// <summary>Błąd wywołania funkcji chmury; komunikat bez tokenu i treści żądania.</summary>
public sealed class CloudApiException(CloudErrorKind kind, string message, string? sqlState = null, Exception? inner = null)
    : Exception(message, inner)
{
    public CloudErrorKind Kind { get; } = kind;

    public string? SqlState { get; } = sqlState;
}

/// <summary>Wynik rejestracji: token (tylko tu, w bazie jest jego skrót) i odcisk klucza zapisanego w chmurze.</summary>
public sealed record EnrollResult(Guid AgentId, string Name, string Token, string KeyFingerprint);

/// <summary>Odpowiedź <c>agent_poll</c>: pełna konfiguracja tylko wtedy, gdy agent znał inną wersję.</summary>
public sealed record PollResult(long Version, int PollMinutes, bool CatalogNeeded, CloudConfigDocument? Config);

/// <summary>Konfiguracja w postaci z chmury (<c>spamkiller.config_json()</c>) – hasła jako szyfrogram z odciskiem klucza.</summary>
public sealed record CloudConfigDocument(
    long Version,
    int PollMinutes,
    int LookBackDays,
    CloudReport? Report,
    CloudGmail? Gmail,
    IReadOnlyList<CloudAccount> Accounts,
    IReadOnlyList<CloudRule> Rules)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static CloudConfigDocument Parse(string json) =>
        JsonSerializer.Deserialize<CloudConfigDocument>(json, JsonOptions)
        ?? throw new JsonException("Pusta konfiguracja z chmury.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

public sealed record CloudReport(string Time, string TimeZone, IReadOnlyList<string> Recipients);

public sealed record CloudGmail(string Address, string? PasswordEnc, string? PasswordKey);

public sealed record CloudAccount(
    Guid Id,
    string Address,
    string? Login,
    string Provider,
    bool Enabled,
    int IntervalMinutes,
    bool Idle,
    string? SpamFolder,
    string? PasswordEnc,
    string? PasswordKey);

public sealed record CloudRule(string Id, string Definition, string Name, string Mode, JsonObject? Parameters);

/// <summary>Funkcje chmury dostępne agentowi (implementacja HTTP: <c>SimpleSpamKiller.Cloud.SupabaseAgentApi</c>).</summary>
/// <exception cref="CloudApiException">Każda metoda – z rodzajem błędu.</exception>
public interface ICloudAgentApi
{
    Task<PollResult> PollAsync(long knownVersion, string catalogHash, string agentVersion, JsonObject status, CancellationToken cancellationToken);

    Task CatalogPutAsync(string hash, JsonArray definitions, string agentVersion, CancellationToken cancellationToken);
}

/// <summary>Ostatnia dobra konfiguracja z chmury na dysku – agent startuje i pracuje bez sieci.</summary>
public interface ICloudConfigCache
{
    Task<CloudConfigDocument?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(CloudConfigDocument document, CancellationToken cancellationToken);
}
