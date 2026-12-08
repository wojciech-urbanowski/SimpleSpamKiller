using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Cloud;

/// <summary>
/// Konfiguracja z chmury (ARCHITEKTURA.md, „Chmura”): przy starcie ostatnia dobra kopia z dysku (agent pracuje bez sieci),
/// potem co <c>pollMinutes</c> jedno wywołanie <c>agent_poll</c> z krótkim stanem agenta – pełna konfiguracja przychodzi
/// tylko po zmianie wersji. Katalog definicji reguł wysyłany, gdy chmura ma inny skrót.
/// </summary>
public sealed class CloudConfigSource(
    ICloudAgentApi api,
    AgentKeyPair key,
    ICloudConfigCache cache,
    AgentStatus status,
    IAgentStore store,
    TimeProvider time,
    ILogger logger) : IConfigSource
{
    /// <summary>Odstęp do pierwszej odpowiedzi chmury (potem – z konfiguracji).</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMinutes(15);

    /// <summary>Ponowienie po błędzie sieci albo serwera.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    /// <summary>Ponowienie po odrzuconym tokenie (agent odwołany – potrzebne <c>enroll</c>).</summary>
    public static readonly TimeSpan RetryAfterUnauthorized = TimeSpan.FromHours(1);

    /// <summary>
    /// Po nowej konfiguracji następne zgłoszenie szybciej: pętle kont startują od nowa, a panel ma zobaczyć ich stan (i czy
    /// zmiana zadziałała) po paru minutach, nie po kwadransie. Jedno dodatkowe wywołanie na zmianę konfiguracji.
    /// </summary>
    public static readonly TimeSpan FollowUpAfterNewConfig = TimeSpan.FromMinutes(2);

    private readonly JsonArray _catalog = RuleCatalogExport.ToJson();
    private IReadOnlyList<string> _problems = [];
    private bool _cacheChecked;
    private long _knownVersion;
    private TimeSpan _pollInterval = DefaultPollInterval;
    private DateTimeOffset? _nextPoll;

    public string Description => "chmura (Supabase)";

    /// <summary>Ostatnia udana rozmowa z chmurą.</summary>
    public DateTimeOffset? LastContact { get; private set; }

    /// <summary>Ostatni błąd chmury (null po udanej rozmowie).</summary>
    public string? LastError { get; private set; }

    public long KnownVersion => _knownVersion;

    public string StatusText
    {
        get
        {
            var contact = LastContact is { } at
                ? $"ostatni kontakt {TimeZoneInfo.ConvertTime(at, time.LocalTimeZone):dd.MM HH:mm}"
                : "jeszcze bez kontaktu";
            var error = LastError is null ? "" : $", błąd: {LastError}";
            return $"chmura, wersja konfiguracji {_knownVersion}, {contact}{error}";
        }
    }

    public async Task<AgentConfig?> LoadIfChangedAsync(CancellationToken cancellationToken)
    {
        AgentConfig? result = null;
        if (!_cacheChecked)
        {
            _cacheChecked = true;
            var cached = await LoadCacheAsync(cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                _knownVersion = cached.Version;
                _pollInterval = PollInterval(cached.PollMinutes);
                result = Map(cached);
                logger.LogInformation("Konfiguracja z kopii na dysku (wersja {Version}).", cached.Version);
            }
        }

        var now = time.GetUtcNow();
        if (_nextPoll is not null && now < _nextPoll)
            return result;

        try
        {
            var poll = await api.PollAsync(_knownVersion, RuleCatalogExport.Hash(_catalog), AppInfo.Version,
                await BuildStatusAsync(now, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            LastContact = now;
            LastError = null;
            _pollInterval = PollInterval(poll.PollMinutes);
            _nextPoll = now + _pollInterval;

            if (poll.CatalogNeeded)
            {
                await api.CatalogPutAsync(RuleCatalogExport.Hash(_catalog), _catalog, AppInfo.Version, cancellationToken).ConfigureAwait(false);
                logger.LogInformation("Katalog definicji reguł wysłany do chmury.");
            }

            if (poll.Config is { } document)
            {
                _nextPoll = now + (FollowUpAfterNewConfig < _pollInterval ? FollowUpAfterNewConfig : _pollInterval);
                await cache.SaveAsync(document, cancellationToken).ConfigureAwait(false);
                _knownVersion = document.Version;
                result = Map(document);
                logger.LogInformation("Nowa konfiguracja z chmury (wersja {Version}).", document.Version);
            }
        }
        catch (CloudApiException e)
        {
            LastError = e.Message;
            var retry = e.Kind == CloudErrorKind.Unauthorized ? RetryAfterUnauthorized : RetryAfterFailure;
            _nextPoll = now + retry;
            if (e.Kind == CloudErrorKind.Unauthorized)
                logger.LogError("Chmura odrzuciła token agenta – zarejestruj agenta ponownie (enroll). {Error}", e.Message);
            else
                logger.LogWarning("Chmura niedostępna ({Error}) – ponowienie za {Minutes} min, praca na dotychczasowej konfiguracji.",
                    e.Message, retry.TotalMinutes);
        }

        return result;
    }

    /// <summary>Konfiguracja dla agenta i jej problemy dla panelu (hasła, raport, reguły pominięte przez agenta).</summary>
    private AgentConfig Map(CloudConfigDocument document)
    {
        var config = CloudConfigMapper.Map(document, key);
        _problems = [.. config.ProblemList, .. RuleSet.Compile(config.Rules).Problems.Select(p => p.Message)];
        return config;
    }

    private async Task<CloudConfigDocument?> LoadCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await cache.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning("Kopia konfiguracji na dysku nieczytelna ({Error}) – czekam na chmurę.", e.Message);
            return null;
        }
    }

    /// <summary>
    /// Krótki stan dla panelu (decyzja użytkownika 2026-12-08): wersja, start, stan kont i liczniki dnia, problemy
    /// konfiguracji, ostatni raport – bez nadawców i tematów wiadomości.
    /// </summary>
    private async Task<JsonObject> BuildStatusAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var midnight = new DateTimeOffset(time.GetLocalNow().Date, time.GetLocalNow().Offset);
        var today = await store.GetActionsAsync(midnight, now.AddSeconds(1), cancellationToken).ConfigureAwait(false);
        var accounts = new JsonArray();
        foreach (var account in status.Accounts)
        {
            var actions = today.Where(a => string.Equals(a.Account, account.Address, StringComparison.OrdinalIgnoreCase)).ToList();
            accounts.Add(new JsonObject
            {
                ["address"] = account.Address,
                ["mode"] = account.Mode,
                ["lastCheck"] = Time(account.LastCheck),
                ["lastSuccess"] = Time(account.LastSuccess),
                ["lastError"] = account.LastError,
                ["failingSince"] = Time(account.FailingSince),
                ["failures"] = account.ConsecutiveFailures,
                ["movedToday"] = actions.Count(a => a.Kind == ActionKind.Moved && !a.DryRun),
                ["testToday"] = actions.Count(a => a.Kind == ActionKind.TestMatch || (a.Kind == ActionKind.Moved && a.DryRun)),
                ["markedToday"] = actions.Where(a => a.Kind == ActionKind.MarkedRead && !a.DryRun).Sum(a => a.Count),
                ["errorsToday"] = actions.Count(a => a.Kind == ActionKind.Error),
            });
        }

        var lastReport = await store.GetLastReportAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["version"] = AppInfo.Version,
            ["host"] = Environment.MachineName,
            ["startedAt"] = Time(status.StartedAt),
            ["keyFingerprint"] = key.Fingerprint,
            ["accounts"] = accounts,
            ["problems"] = new JsonArray([.. _problems.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["report"] = new JsonObject
            {
                ["lastDay"] = lastReport?.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["lastSentAt"] = Time(lastReport?.SentAt),
                ["problem"] = status.ReportProblem,
            },
        };
    }

    private static TimeSpan PollInterval(int minutes) => TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 1440));

    private static string? Time(DateTimeOffset? at) =>
        at?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
