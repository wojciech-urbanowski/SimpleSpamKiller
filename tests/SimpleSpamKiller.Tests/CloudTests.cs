using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using SimpleSpamKiller.Cloud;
using SimpleSpamKiller.Cloud.Admin;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Cloud;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

/// <summary>Jedna para kluczy na wszystkie testy – RSA-3072 generuje się długo.</summary>
internal static class TestKeys
{
    public static readonly AgentKeyPair Agent = AgentKeyPair.Generate();
    public static readonly AgentKeyPair Other = AgentKeyPair.Generate();
}

public class AgentKeysTests
{
    [Fact]
    public void EncryptedWithPublicKeyDecryptsOnlyWithMatchingPrivateKey()
    {
        var ciphertext = AgentKeys.Encrypt(TestKeys.Agent.PublicKey, "Zażółć-hasło 123!");

        Assert.Equal("Zażółć-hasło 123!", TestKeys.Agent.TryDecrypt(ciphertext));
        Assert.Null(TestKeys.Other.TryDecrypt(ciphertext));
        Assert.Null(TestKeys.Agent.TryDecrypt("to nie jest base64"));
    }

    [Fact]
    public void FingerprintIsSha256OfSpkiLikeInDatabase()
    {
        // spamkiller.key_fingerprint: left(encode(sha256(decode(public_key, 'base64')), 'hex'), 16)
        var expected = Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(TestKeys.Agent.PublicKey)))[..16];

        Assert.Equal(expected, TestKeys.Agent.Fingerprint);
        Assert.Matches("^[0-9a-f]{16}$", TestKeys.Agent.Fingerprint);
        Assert.NotEqual(TestKeys.Agent.Fingerprint, TestKeys.Other.Fingerprint);
    }

    [Fact]
    public void PrivateKeyPemRoundTrips()
    {
        using var restored = AgentKeyPair.FromPem(TestKeys.Agent.ExportPrivateKeyPem());

        Assert.Equal(TestKeys.Agent.PublicKey, restored.PublicKey);
        Assert.Equal("x", restored.TryDecrypt(AgentKeys.Encrypt(TestKeys.Agent.PublicKey, "x")));
    }

    [Fact]
    public void PublicKeyFitsDatabaseLimitsAndTooLongPlaintextIsRefused()
    {
        Assert.InRange(TestKeys.Agent.PublicKey.Length, 200, 2000);
        Assert.Matches("^[A-Za-z0-9+/]+=*$", TestKeys.Agent.PublicKey);
        Assert.Throws<ArgumentException>(() => AgentKeys.Encrypt(TestKeys.Agent.PublicKey, new string('x', AgentKeys.MaxPlaintextBytes + 1)));
    }
}

public class CloudConfigMapperTests
{
    private static CloudConfigDocument Document(
        IReadOnlyList<CloudAccount>? accounts = null,
        CloudGmail? gmail = null,
        CloudReport? report = null,
        IReadOnlyList<CloudRule>? rules = null) =>
        new(7, 15, 7, report, gmail, accounts ?? [], rules ?? []);

    private static CloudAccount Account(string address, string? password, string? keyFingerprint = null) => new(
        Guid.NewGuid(), address, null, "o2", true, 2, true, null,
        password is null ? null : AgentKeys.Encrypt(TestKeys.Agent.PublicKey, password),
        password is null ? null : keyFingerprint ?? TestKeys.Agent.Fingerprint);

    [Fact]
    public void PasswordsAreDecryptedInMemory()
    {
        var config = CloudConfigMapper.Map(Document(
            [Account("a@o2.example", "haslo-a")],
            new CloudGmail("nadawca@example.com", AgentKeys.Encrypt(TestKeys.Agent.PublicKey, "abcd efgh ijkl mnop"), TestKeys.Agent.Fingerprint),
            new CloudReport("21:30", "Europe/Warsaw", ["ja@example.com"])), TestKeys.Agent);

        var account = Assert.Single(config.Accounts);
        Assert.Equal("haslo-a", account.Password);
        Assert.Null(account.PasswordProblem);
        Assert.True(account.UseIdle);
        Assert.Equal("abcdefghijklmnop", config.Gmail!.AppPassword);
        Assert.Equal(new TimeOnly(21, 30), config.Report!.Time);
        Assert.Empty(config.ProblemList);
    }

    [Fact]
    public void PasswordForAnotherKeyOrMissingBecomesAccountProblem()
    {
        var foreign = new CloudAccount(Guid.NewGuid(), "b@o2.example", null, "o2", true, 2, false, null,
            AgentKeys.Encrypt(TestKeys.Other.PublicKey, "x"), TestKeys.Other.Fingerprint);
        var config = CloudConfigMapper.Map(Document([foreign, Account("c@o2.example", null)]), TestKeys.Agent);

        Assert.Contains("innego klucza", config.Accounts[0].PasswordProblem);
        Assert.Contains("wpisz je ponownie", config.Accounts[0].PasswordProblem);
        Assert.Contains("brak hasła", config.Accounts[1].PasswordProblem);
        Assert.All(config.Accounts, a => Assert.Equal(string.Empty, a.Password));
    }

    [Fact]
    public void UnusableGmailPasswordDropsSenderWithProblem()
    {
        var config = CloudConfigMapper.Map(Document(gmail: new CloudGmail("nadawca@example.com",
            AgentKeys.Encrypt(TestKeys.Other.PublicKey, "x"), TestKeys.Other.Fingerprint)), TestKeys.Agent);

        Assert.Null(config.Gmail);
        Assert.Contains(config.ProblemList, p => p.Contains("nadawcy", StringComparison.Ordinal) && p.Contains("Raport nie wyjdzie", StringComparison.Ordinal));
    }

    [Fact]
    public void RulesAndInvalidReportSettingsAreMapped()
    {
        var parameters = new JsonObject { ["address"] = "o2@o2.pl", ["text"] = " /o2" };
        var config = CloudConfigMapper.Map(Document(
            report: new CloudReport("25:99", "Europe/Atlantyda", ["ja@example.com"]),
            rules: [new CloudRule("o2-ads", "sender-name-ends-with", "Reklamy o2", "test", parameters)]), TestKeys.Agent);

        var rule = Assert.Single(config.Rules);
        Assert.Equal(RuleMode.Test, rule.Mode);
        Assert.Equal(" /o2", rule.Parameters["text"].GetString());
        Assert.Empty(RuleSet.Compile(config.Rules).Problems);
        Assert.Equal(ReportConfig.DefaultTime, config.Report!.Time);
        Assert.Equal(ReportConfig.DefaultTimeZoneId, config.Report.TimeZoneId);
        Assert.Equal(2, config.ProblemList.Count);
    }

    [Fact]
    public void DocumentJsonRoundTripsLikeCache()
    {
        var document = Document([Account("a@o2.example", "x")], rules: [new CloudRule("r", "subject-contains", "R", "active", new JsonObject { ["text"] = "x" })]);

        var restored = CloudConfigDocument.Parse(document.ToJson());

        Assert.Equal(document.Version, restored.Version);
        Assert.Equal("a@o2.example", Assert.Single(restored.Accounts).Address);
        Assert.Equal("x", restored.Rules[0].Parameters!["text"]!.GetValue<string>());
    }
}

public class CloudConfigSourceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedTime _time = new(Start);
    private readonly FakeCloudApi _api = new();
    private readonly MemoryCache _cache = new();
    private readonly AgentStatus _status = new(Start);
    private readonly InMemoryAgentStore _store = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private CloudConfigSource Source() =>
        new(_api, TestKeys.Agent, _cache, _status, _store, _time, NullLogger.Instance);

    private static CloudConfigDocument Config(long version) =>
        new(version, 10, 7, null, null, [new CloudAccount(Guid.NewGuid(), "a@o2.example", null, "o2", true, 2, false, null,
            AgentKeys.Encrypt(TestKeys.Agent.PublicKey, "haslo"), TestKeys.Agent.Fingerprint)], []);

    [Fact]
    public async Task PollsOnStartThenOnlyAfterIntervalAndGetsConfigOnlyOnNewVersion()
    {
        var source = Source();
        _api.Responses.Enqueue(new PollResult(3, 10, false, Config(3)));
        _api.Responses.Enqueue(new PollResult(3, 10, false, null));

        var first = await source.LoadIfChangedAsync(Token);
        Assert.Equal("haslo", Assert.Single(first!.Accounts).Password);
        Assert.Equal(0, _api.Polls[0].KnownVersion);
        Assert.Equal(3, (await _cache.LoadAsync(Token))!.Version);

        // Po nowej konfiguracji szybkie zgłoszenie stanu (2 min), potem zwykły odstęp z konfiguracji (10 min).
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await source.LoadIfChangedAsync(Token));
        Assert.Single(_api.Polls);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await source.LoadIfChangedAsync(Token));
        Assert.Equal(3, _api.Polls[1].KnownVersion);
        Assert.Contains("wersja konfiguracji 3", source.StatusText);

        _api.Responses.Enqueue(new PollResult(3, 10, false, null));
        _time.Advance(TimeSpan.FromMinutes(9));
        Assert.Null(await source.LoadIfChangedAsync(Token));
        Assert.Equal(2, _api.Polls.Count);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await source.LoadIfChangedAsync(Token));
        Assert.Equal(3, _api.Polls.Count);
    }

    [Fact]
    public async Task StartsFromCacheWithoutNetwork()
    {
        await _cache.SaveAsync(Config(5), Token);
        _api.Failures.Enqueue(new CloudApiException(CloudErrorKind.Unavailable, "brak sieci"));
        var source = Source();

        var config = await source.LoadIfChangedAsync(Token);

        Assert.NotNull(config);
        Assert.Equal(5, source.KnownVersion);
        Assert.Contains("brak sieci", source.StatusText);

        // Ponowienie po 5 min, z wersją z kopii.
        _api.Responses.Enqueue(new PollResult(5, 10, false, null));
        _time.Advance(CloudConfigSource.RetryAfterFailure);
        Assert.Null(await source.LoadIfChangedAsync(Token));
        Assert.Equal(5, _api.Polls.Last().KnownVersion);
    }

    [Fact]
    public async Task SendsCatalogWhenCloudHasDifferentHash()
    {
        _api.Responses.Enqueue(new PollResult(1, 15, true, null));

        await Source().LoadIfChangedAsync(Token);

        var (hash, definitions) = Assert.Single(_api.Catalogs);
        Assert.Equal(RuleCatalogExport.Hash(RuleCatalogExport.ToJson()), hash);
        Assert.Equal(RuleCatalog.Default.Count, definitions.Count);
        Assert.Equal(hash, _api.Polls[0].CatalogHash);
    }

    [Fact]
    public async Task RevokedTokenIsRetriedHourly()
    {
        _api.Failures.Enqueue(new CloudApiException(CloudErrorKind.Unauthorized, "nieznany lub unieważniony token agenta"));
        var source = Source();
        await source.LoadIfChangedAsync(Token);

        _time.Advance(TimeSpan.FromMinutes(59));
        await source.LoadIfChangedAsync(Token);
        Assert.Single(_api.Polls);
        _time.Advance(TimeSpan.FromMinutes(1));
        _api.Responses.Enqueue(new PollResult(1, 15, false, null));
        await source.LoadIfChangedAsync(Token);
        Assert.Equal(2, _api.Polls.Count);
    }

    [Fact]
    public async Task StatusHasAccountsAndTodayCountsButNoMessageDetails()
    {
        _status.ReportSuccess("a@o2.example", Start.AddMinutes(-1));
        _store.Actions.Add(new ActionRecord(Start.AddHours(-1), "a@o2.example", ActionKind.Moved, "r", "Reklamy", "Play /o2 <o2@o2.pl>", "Tajny temat"));
        _store.Actions.Add(new ActionRecord(Start.AddHours(-1), "a@o2.example", ActionKind.MarkedRead, "m", "Stare", Count: 4));
        _api.Responses.Enqueue(new PollResult(1, 15, false, null));

        await Source().LoadIfChangedAsync(Token);

        var status = _api.Polls[0].Status;
        var account = status["accounts"]![0]!;
        Assert.Equal(1, account["movedToday"]!.GetValue<int>());
        Assert.Equal(4, account["markedToday"]!.GetValue<int>());
        Assert.Equal(TestKeys.Agent.Fingerprint, status["keyFingerprint"]!.GetValue<string>());
        Assert.DoesNotContain("Tajny temat", status.ToJsonString());
        Assert.DoesNotContain("Play", status.ToJsonString());
    }

    [Fact]
    public async Task StatusCarriesConfigProblemsAndLastReport()
    {
        // Hasło nadawcy dla innego klucza i reguła z nieznaną definicją: agent pracuje dalej, a panel widzi oba problemy
        // (problem hasła konta idzie w stanie konta – lastError).
        var config = Config(4) with
        {
            Gmail = new CloudGmail("nadawca@example.com", AgentKeys.Encrypt(TestKeys.Other.PublicKey, "haslo"), TestKeys.Other.Fingerprint),
            Rules = [new CloudRule("x", "no-such-rule", "Nieznana", "active", [])],
        };
        _store.Reports.Add(new SentReport(new DateOnly(2026, 12, 7), Start.AddDays(-2), Start.AddDays(-1), Start.AddDays(-1)));
        _status.ReportProblem = "Raport za 08.12.2026 nie wyszedł: brak nadawcy (adres Gmail albo hasło aplikacji).";
        _api.Responses.Enqueue(new PollResult(4, 15, false, config));
        _api.Responses.Enqueue(new PollResult(4, 15, false, null));

        var source = Source();
        await source.LoadIfChangedAsync(Token);
        _time.Advance(CloudConfigSource.FollowUpAfterNewConfig);
        await source.LoadIfChangedAsync(Token);

        var status = _api.Polls[1].Status;
        var problems = status["problems"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();
        Assert.Contains(problems, p => p.Contains("innego klucza", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Nieznana", StringComparison.Ordinal));
        Assert.Equal("2026-12-07", status["report"]!["lastDay"]!.GetValue<string>());
        Assert.Contains("brak nadawcy", status["report"]!["problem"]!.GetValue<string>());
    }

    private sealed class MemoryCache : ICloudConfigCache
    {
        private string? _json;

        public Task<CloudConfigDocument?> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_json is null ? null : CloudConfigDocument.Parse(_json));

        public Task SaveAsync(CloudConfigDocument document, CancellationToken cancellationToken)
        {
            _json = document.ToJson();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCloudApi : ICloudAgentApi
    {
        public Queue<PollResult> Responses { get; } = new();

        public Queue<CloudApiException> Failures { get; } = new();

        public List<(long KnownVersion, string CatalogHash, JsonObject Status)> Polls { get; } = [];

        public List<(string Hash, JsonArray Definitions)> Catalogs { get; } = [];

        public Task<PollResult> PollAsync(long knownVersion, string catalogHash, string agentVersion, JsonObject status, CancellationToken cancellationToken)
        {
            Polls.Add((knownVersion, catalogHash, status));
            if (Failures.TryDequeue(out var failure))
                return Task.FromException<PollResult>(failure);
            return Task.FromResult(Responses.Dequeue());
        }

        public Task CatalogPutAsync(string hash, JsonArray definitions, string agentVersion, CancellationToken cancellationToken)
        {
            Catalogs.Add((hash, definitions));
            return Task.CompletedTask;
        }
    }
}

public class CloudPiecesTests
{
    [Fact]
    public void CatalogExportIsStableAndHasAllDefinitions()
    {
        var catalog = RuleCatalogExport.ToJson();

        Assert.Equal(RuleCatalog.Default.Count, catalog.Count);
        Assert.Equal(RuleCatalogExport.Hash(catalog), RuleCatalogExport.Hash(RuleCatalogExport.ToJson()));
        var o2 = catalog.Single(d => d!["id"]!.GetValue<string>() == "sender-name-ends-with")!;
        Assert.Equal("move-to-spam", o2["action"]!.GetValue<string>());
        Assert.Equal(["address", "text"], o2["parameters"]!.AsArray().Select(p => p!["kind"]!.GetValue<string>()));
        Assert.Equal("mark-read", catalog.Single(d => d!["id"]!.GetValue<string>() == "mark-old-read")!["action"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"code":"28000","message":"SimpleSpamKiller: nieznany lub unieważniony token agenta"}""", CloudErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, """{"code":"PGRST202","message":"Could not find the function"}""", CloudErrorKind.Invalid)]
    [InlineData(HttpStatusCode.Unauthorized, """{"message":"Invalid API key"}""", CloudErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>bramka</html>", CloudErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, """{"code":"22023","message":"zła postać"}""", CloudErrorKind.Invalid)]
    public void DataApiErrorsMapToKinds(HttpStatusCode status, string body, CloudErrorKind expected)
    {
        var error = SupabaseAgentApi.Failure("agent_poll", status, body);

        Assert.Equal(expected, error.Kind);
        Assert.StartsWith("agent_poll: ", error.Message);
    }

    [Fact]
    public void ExampleAgentFileLoadsAndSecretKeyIsRefused()
    {
        var path = RepoFiles.Find("examples/agent.json");
        var settings = AgentCloudSettings.Load(path);

        Assert.True(AgentCloudSettings.HasCloudSection(path));
        Assert.False(AgentCloudSettings.HasCloudSection(RepoFiles.Find("examples/dev-config.json")));
        Assert.Equal("abcdefghijklmnopqrst.supabase.co", settings.Url.Host);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(path)!, AgentCloudSettings.DefaultTokenFile), settings.TokenPath);

        var secret = Path.Combine(Path.GetTempPath(), $"ssk-agent-{Guid.NewGuid():N}.json");
        File.WriteAllText(secret, """{ "cloud": { "url": "https://abcdefghijklmnopqrst.supabase.co", "publishableKey": "sb_secret_x" } }""");
        try
        {
            Assert.Contains("TAJNY", Assert.Throws<InvalidDataException>(() => AgentCloudSettings.Load(secret)).Message);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void ExampleAdminFileLoads()
    {
        var settings = CloudAdminSettings.Load(RepoFiles.Find("examples/cloud-admin.json"));

        Assert.Equal("abcdefghijklmnopqrst", settings.ProjectRef);
        Assert.Equal(CloudAdminSettings.DefaultDatabaseHost, settings.DatabaseHost);
        Assert.Equal("projekt Supabase abcdefghijklmnopqrst", settings.ToString());
    }

    [Fact]
    public void EmbeddedRootCertificateHasExpectedThumbprint()
    {
        using var certificate = SupabaseRootCertificate.Load();

        Assert.True(certificate.NotAfter > new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void MigrationsAreEmbeddedInOrder()
    {
        var migrations = Migration.Embedded();

        Assert.NotEmpty(migrations);
        Assert.Equal(migrations.OrderBy(m => m.Version, StringComparer.Ordinal), migrations);
        Assert.Equal("core", migrations[0].Name);
    }

    [Fact]
    public void EveryUpdateAndDeleteInMigrationsHasWhere()
    {
        // Data API ładuje pg_safeupdate: UPDATE/DELETE bez WHERE kończy się błędem tylko przez Data API (testy SQL wprost
        // by go nie zobaczyły) – stąd sprawdzenie tekstu migracji (wzorzec z Glebosaurusa).
        foreach (var migration in Migration.Embedded())
        {
            var sql = Regex.Replace(migration.Sql, "--[^\n]*", string.Empty);
            foreach (Match statement in Regex.Matches(sql, @"\b(update\s+spamkiller\.\w+\s+set|delete\s+from\s+spamkiller\.\w+)[^;]*;", RegexOptions.IgnoreCase))
                Assert.True(Regex.IsMatch(statement.Value, @"\bwhere\b", RegexOptions.IgnoreCase), $"{migration.Name}: bez WHERE: {statement.Value[..Math.Min(80, statement.Value.Length)]}");
        }
    }

    [Fact]
    public void ImportValidationReportsRuleAndIdProblems()
    {
        var config = new AgentConfig(
            [new AccountConfig("a@o2.example", null, new string('x', AgentKeys.MaxPlaintextBytes + 1), "o2")],
            [Rule.Instance("subject-contains", new { text = "x" }, id: "Złe ID"), Rule.Instance("no-such", new { text = "x" }, id: "ok")],
            7);

        var errors = CloudAdmin.Validate(config);

        Assert.Contains(errors, e => e.Contains("identyfikator", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("nieznana definicja", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("hasło dłuższe", StringComparison.Ordinal));
    }

    [Fact]
    public void RulesOnlyImportValidationReportsMissingRulesAndProblems()
    {
        Assert.Contains("nie ma reguł", Assert.Single(CloudAdmin.ValidateRules([])));

        var errors = CloudAdmin.ValidateRules(
            [Rule.Instance("subject-contains", new { text = "x" }, id: "Złe ID"), Rule.Instance("no-such", new { text = "x" }, id: "ok")]);
        Assert.Contains(errors, e => e.Contains("identyfikator", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("nieznana definicja", StringComparison.Ordinal));
        Assert.Empty(CloudAdmin.ValidateRules([Rule.Instance("subject-contains", new { text = "x" }, id: "ok")]));
    }
}
