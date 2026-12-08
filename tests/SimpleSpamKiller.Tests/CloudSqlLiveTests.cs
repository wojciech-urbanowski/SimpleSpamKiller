using System.Text.Json.Nodes;
using Npgsql;
using SimpleSpamKiller.Cloud;
using SimpleSpamKiller.Cloud.Admin;
using SimpleSpamKiller.Core.Cloud;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Próby na PRÓBNYM projekcie Supabase – tylko na żądanie: <c>SSK_CLOUD_TESTS=1</c> i <c>local/cloud-admin.test.json</c>
/// (z kluczem publikowalnym). Test CZYŚCI dane SimpleSpamKillera w tym projekcie (agenci, konta, reguły, katalog), więc
/// odmawia pracy, gdy projekt jest tym samym co w <c>local/cloud-admin.json</c> (prawdziwy).
/// </summary>
public class CloudSqlLiveTests
{
    private const string EnabledVariable = "SSK_CLOUD_TESTS";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AgentFlowThroughDataApi()
    {
        var admin = RequireTestProject();
        await using var dataSource = admin.CreateDataSource("simplespamkiller-tests");
        await MigrationRunner.ApplyAsync(dataSource, Migration.Embedded(), null, Token);
        Assert.True((await MigrationRunner.StatusAsync(dataSource, Migration.Embedded(), Token)).UpToDate);
        await ResetAsync(dataSource);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var code = await CloudAdmin.CreateEnrollmentCodeAsync(dataSource, "ssk-test", 1, Token);
        var enrolled = await SupabaseAgentApi.EnrollAsync(http, admin.Url, admin.PublishableKey!, code, TestKeys.Agent.PublicKey, Token);
        Assert.Equal(TestKeys.Agent.Fingerprint, enrolled.KeyFingerprint);
        Assert.Equal("ssk-test", enrolled.Name);

        // Kod jest jednorazowy.
        var reused = await Assert.ThrowsAsync<CloudApiException>(() =>
            SupabaseAgentApi.EnrollAsync(http, admin.Url, admin.PublishableKey!, code, TestKeys.Agent.PublicKey, Token));
        Assert.Equal(CloudErrorKind.Unauthorized, reused.Kind);

        var api = new SupabaseAgentApi(http, admin.Url, admin.PublishableKey!, enrolled.Token);
        var catalog = RuleCatalogExport.ToJson();
        var hash = RuleCatalogExport.Hash(catalog);
        var status = new JsonObject { ["version"] = "test", ["accounts"] = new JsonArray(new JsonObject { ["address"] = "a@o2.example" }) };

        var first = await api.PollAsync(0, hash, "test", status, Token);
        Assert.NotNull(first.Config);
        Assert.True(first.CatalogNeeded);
        Assert.Equal(15, first.PollMinutes);
        Assert.Equal(first.Version, (await CloudAdmin.ActiveAgentAsync(dataSource, Token))!.ConfigVersionSeen);

        await api.CatalogPutAsync(hash, catalog, "test", Token);
        var unchanged = await api.PollAsync(first.Version, hash, "test", status, Token);
        Assert.Null(unchanged.Config);
        Assert.False(unchanged.CatalogNeeded);

        var config = new AgentConfig(
            [new AccountConfig("a@o2.example", "a", "haslo-a", "o2", IntervalMinutes: 3, UseIdle: true),
             new AccountConfig("b@o2.example", null, "Zażółć-hasło", "o2")],
            [Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" }, id: "o2-ads"),
             Rule.Instance("mark-old-read", new { days = 7 }, RuleMode.Test, id: "old")],
            5,
            new ReportConfig(new TimeOnly(23, 55), "Europe/Warsaw", ["ja@example.com"]),
            new GmailConfig("nadawca@example.com", "abcdefghijklmnop"));
        var imported = await CloudAdmin.ImportAsync(dataSource, config, Token);
        Assert.True(imported.ConfigVersion > first.Version);

        var changed = await api.PollAsync(first.Version, hash, "test", status, Token);
        Assert.Equal(imported.ConfigVersion, changed.Version);
        var mapped = CloudConfigMapper.Map(changed.Config!, TestKeys.Agent);
        Assert.Equal(["haslo-a", "Zażółć-hasło"], mapped.Accounts.Select(a => a.Password));
        Assert.Equal("a", mapped.Accounts[0].Login);
        Assert.True(mapped.Accounts[0].UseIdle);
        Assert.Equal("abcdefghijklmnop", mapped.Gmail!.AppPassword);
        Assert.Equal(5, mapped.LookBackDays);
        Assert.Empty(RuleSet.Compile(mapped.Rules).Problems);
        Assert.Empty(mapped.ProblemList);

        // Ponowny import tego samego pliku: konta po adresie (bez duplikatów), wersja rośnie.
        var again = await CloudAdmin.ImportAsync(dataSource, config with { Accounts = [config.Accounts[1]] }, Token);
        Assert.Equal(imported.ConfigVersion + 1, again.ConfigVersion); // jeden import = jedna zmiana wersji
        Assert.Equal(1, (await CloudAdmin.StateAsync(dataSource, Token)).Accounts);

        var state = await CloudAdmin.StateAsync(dataSource, Token);
        Assert.Equal(hash, state.CatalogHash);
        Assert.NotNull(state.Agent!.LastSeenAt);
        Assert.Contains("a@o2.example", state.Agent.StatusJson);

        // Nowa rejestracja odwołuje poprzedniego agenta.
        var second = await SupabaseAgentApi.EnrollAsync(http, admin.Url, admin.PublishableKey!,
            await CloudAdmin.CreateEnrollmentCodeAsync(dataSource, "ssk-test-2", 1, Token), TestKeys.Other.PublicKey, Token);
        var revoked = await Assert.ThrowsAsync<CloudApiException>(() => api.PollAsync(0, hash, "test", status, Token));
        Assert.Equal(CloudErrorKind.Unauthorized, revoked.Kind);
        Assert.Equal(TestKeys.Other.Fingerprint, second.KeyFingerprint);
        Assert.Equal("ssk-test-2", (await CloudAdmin.ActiveAgentAsync(dataSource, Token))!.Name);

        await ResetAsync(dataSource);
    }

    private static CloudAdminSettings RequireTestProject()
    {
        var testPath = LocalFile("local/cloud-admin.test.json");
        Assert.SkipUnless(Environment.GetEnvironmentVariable(EnabledVariable) == "1" && testPath is not null,
            $"Próba na próbnym projekcie Supabase – wymaga {EnabledVariable}=1 i pliku local/cloud-admin.test.json.");
        var settings = CloudAdminSettings.Load(testPath!);
        if (LocalFile("local/cloud-admin.json") is { } realPath && CloudAdminSettings.Load(realPath).ProjectRef == settings.ProjectRef)
            Assert.Fail("local/cloud-admin.test.json wskazuje PRAWDZIWY projekt (ten sam co local/cloud-admin.json) – test czyści dane, odmowa.");
        Assert.SkipWhen(settings.PublishableKey is null, "local/cloud-admin.test.json bez publishableKey.");
        return settings;
    }

    private static async Task ResetAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand("""
            delete from spamkiller.enrollment_codes where true;
            delete from spamkiller.agents where true;
            delete from spamkiller.accounts where true;
            delete from spamkiller.rule_instances where true;
            delete from spamkiller.rule_definitions where true;
            delete from spamkiller.catalog where true;
            update spamkiller.settings set gmail_address = null, gmail_password_enc = null, gmail_password_key = null,
                   report_recipients = '{}', look_back_days = 7, poll_minutes = 15 where id = 1;
            """);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static string? LocalFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SimpleSpamKiller.slnx")))
            {
                var path = Path.Combine(dir.FullName, relative);
                return File.Exists(path) ? path : null;
            }
        }

        return null;
    }
}
