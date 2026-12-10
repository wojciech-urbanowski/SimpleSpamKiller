using System.Text.Json;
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
        await PrepareAsync(dataSource);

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

    /// <summary>
    /// Funkcje panelu (owner_*) jako zalogowany właściciel z TOTP – rola authenticated i żądania tokenu tak, jak ustawia je
    /// Data API, każde wywołanie we własnej transakcji. Konto Auth testu (ssk-test-…@example.com) znika na końcu.
    /// </summary>
    [Fact]
    public async Task OwnerFunctionsForPanel()
    {
        var admin = RequireTestProject();
        await using var dataSource = admin.CreateDataSource("simplespamkiller-tests");
        await PrepareAsync(dataSource);

        // Agent z katalogiem (przez Data API, jak naprawdę).
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var enrolled = await SupabaseAgentApi.EnrollAsync(http, admin.Url, admin.PublishableKey!,
            await CloudAdmin.CreateEnrollmentCodeAsync(dataSource, "ssk-test", 1, Token), TestKeys.Agent.PublicKey, Token);
        var api = new SupabaseAgentApi(http, admin.Url, admin.PublishableKey!, enrolled.Token);
        var catalog = RuleCatalogExport.ToJson();
        await api.CatalogPutAsync(RuleCatalogExport.Hash(catalog), catalog, "test", Token);

        await using (var owner = await OwnerSession.StartAsync(dataSource))
        {
            // Dostęp: samo hasło (aal1), konto spoza właścicieli i anon – odmowa.
            Assert.Contains("mfa_required", (await owner.FailsAsync("42501", "owner_info", aal: "aal1")).MessageText);
            Assert.Contains("not_owner", (await owner.FailsAsync("42501", "owner_info", subject: Guid.NewGuid())).MessageText);
            await owner.FailsAsync("42501", "owner_config", role: "anon");
            Assert.Equal(OwnerFunctions, await owner.AdminListAsync("""
                select coalesce(jsonb_agg(p.proname order by p.proname), '[]')::text from pg_proc p
                 where p.pronamespace = 'public'::regnamespace and has_function_privilege('authenticated', p.oid, 'execute')
                   and p.prorettype not in ('trigger'::regtype, 'event_trigger'::regtype)
                """));

            var info = await owner.CallAsync("owner_info");
            Assert.Equal(owner.Email, info.GetProperty("email").GetString());
            Assert.Contains("20261208180000", info.GetProperty("migrations").EnumerateArray().Select(m => m.GetString()));

            var config = await owner.CallAsync("owner_config");
            var version = config.GetProperty("configVersion").GetInt64();
            Assert.Equal(RuleCatalog.Default.Count, config.GetProperty("definitions").GetArrayLength());
            Assert.Equal(TestKeys.Agent.Fingerprint, config.GetProperty("agent").GetProperty("keyFingerprint").GetString());
            Assert.Equal(TestKeys.Agent.PublicKey, config.GetProperty("agent").GetProperty("publicKey").GetString());
            Assert.Equal(0, config.GetProperty("accounts").GetArrayLength());

            // Konto z hasłem zaszyfrowanym kluczem agenta (tak jak strona): wersja + 1, agent odszyfrowuje.
            JsonObject Password(string text, AgentKeyPair? key = null) => new()
            {
                ["enc"] = AgentKeys.Encrypt((key ?? TestKeys.Agent).PublicKey, text), ["key"] = (key ?? TestKeys.Agent).Fingerprint,
            };
            var saved = await owner.CallAsync("owner_account_save", ("p_version", version), ("p", new JsonObject
            {
                ["address"] = " Ktos@O2.example ", ["login"] = "ktos", ["intervalMinutes"] = 3, ["idle"] = true,
                ["password"] = Password("Zażółć-hasło"),
            }));
            Assert.Equal(version + 1, saved.GetProperty("version").GetInt64());
            version++;
            var accountId = saved.GetProperty("id").GetGuid();

            var conflict = await owner.FailsAsync("PT409", "owner_account_save", ("p_version", version - 1), ("p", new JsonObject { ["address"] = "b@o2.example" }));
            Assert.Contains("conflict", conflict.MessageText);
            Assert.Contains("innym kluczem", (await owner.FailsAsync("PT409", "owner_account_save", ("p_version", version),
                ("p", new JsonObject { ["address"] = "b@o2.example", ["password"] = Password("x", TestKeys.Other) }))).MessageText);
            Assert.Contains("już jest", (await owner.FailsAsync("22023", "owner_account_save", ("p_version", version),
                ("p", new JsonObject { ["address"] = "KTOS@o2.example" }))).MessageText);

            // Zmiana bez hasła zostawia hasło.
            version = (await owner.CallAsync("owner_account_save", ("p_version", version), ("p", new JsonObject
            {
                ["id"] = accountId.ToString(), ["address"] = "ktos@o2.example", ["login"] = "ktos", ["intervalMinutes"] = 5,
                ["idle"] = false, ["enabled"] = true, ["note"] = "  konto rodzinne  ",
            }))).GetProperty("version").GetInt64();

            // Reguły: domyślnie próbne, parametry znormalizowane jak w programie (spacje tekstu zostają).
            var o2 = await owner.CallAsync("owner_rule_save", ("p_version", version), ("p", new JsonObject
            {
                ["definition"] = "sender-name-ends-with", ["name"] = "Reklamy o2",
                ["parameters"] = new JsonObject { ["address"] = " O2@O2.PL ", ["text"] = " /o2" },
            }));
            Assert.Equal(version + 1, o2.GetProperty("version").GetInt64());
            version = o2.GetProperty("version").GetInt64();
            var blacklist = await owner.CallAsync("owner_rule_save", ("p_version", version), ("p", new JsonObject
            {
                ["definition"] = "sender-domain-in", ["name"] = "Czarna lista", ["mode"] = "active",
                ["parameters"] = new JsonObject { ["domains"] = new JsonArray("@Spam.example>", "spam.example", "inny.example") },
            }));
            version = blacklist.GetProperty("version").GetInt64();

            foreach (var (parameters, expected) in new (JsonObject, string)[]
            {
                (new() { ["domains"] = new JsonArray() }, "lista jest pusta"),
                (new() { ["domains"] = new JsonArray("bez-kropki") }, "nie jest domeną"),
                (new() { ["domains"] = new JsonArray("a.example"), ["inny"] = 1 }, "nieznany parametr"),
                (new(), "brak wartości"),
            })
            {
                var error = await owner.FailsAsync("22023", "owner_rule_save", ("p_version", version), ("p", new JsonObject
                {
                    ["definition"] = "sender-domain-in", ["name"] = "Zła", ["parameters"] = parameters,
                }));
                Assert.Contains(expected, error.MessageText);
                Assert.Contains("Reguła „Zła”", error.MessageText);
            }

            Assert.Contains("liczba dni", (await owner.FailsAsync("22023", "owner_rule_save", ("p_version", version), ("p", new JsonObject
            {
                ["definition"] = "mark-old-read", ["name"] = "Stare", ["parameters"] = new JsonObject { ["days"] = 7.5 },
            }))).MessageText);
            Assert.Contains("nie ma w katalogu", (await owner.FailsAsync("22023", "owner_rule_save", ("p_version", version), ("p", new JsonObject
            {
                ["definition"] = "no-such-rule", ["name"] = "Nieznana", ["parameters"] = new JsonObject(),
            }))).MessageText);

            version = (await owner.CallAsync("owner_rule_mode", ("p_version", version), ("p_id", o2.GetProperty("id").GetString()),
                ("p_mode", "active"))).GetProperty("version").GetInt64();

            // Ustawienia: odbiorcy bez powtórzeń, nadawca z hasłem; zmiana adresu nadawcy kasuje jego hasło.
            Assert.Contains("GG:MM", (await owner.FailsAsync("22023", "owner_settings_save", ("p_version", version),
                ("p", new JsonObject { ["reportTime"] = "24:00" }))).MessageText);
            Assert.Contains("Strefa", (await owner.FailsAsync("22023", "owner_settings_save", ("p_version", version),
                ("p", new JsonObject { ["reportTimeZone"] = "Europe/Nigdzie" }))).MessageText);
            var settings = await owner.CallAsync("owner_settings_save", ("p_version", version), ("p", new JsonObject
            {
                ["reportTime"] = "22:30", ["reportTimeZone"] = "Europe/Warsaw", ["lookBackDays"] = 3, ["pollMinutes"] = 10,
                ["reportRecipients"] = new JsonArray("Ja@Example.com", "ja@example.com", "ty@example.com"),
                ["gmailAddress"] = "nadawca@example.com", ["gmailPassword"] = Password("abcd efgh ijkl mnop"),
            }));
            Assert.Equal(version + 1, settings.GetProperty("version").GetInt64());
            version++;

            // Konfiguracja dla agenta: wszystko z panelu działa w programie.
            var document = JsonSerializer.Deserialize<CloudConfigDocument>(await owner.AdminScalarAsync("select spamkiller.config_json()::text"),
                CloudConfigDocument.JsonOptions)!;
            Assert.Equal(version, document.Version);
            var mapped = CloudConfigMapper.Map(document, TestKeys.Agent);
            Assert.Empty(mapped.ProblemList);
            var account = Assert.Single(mapped.Accounts);
            Assert.Equal(("ktos@o2.example", "ktos", "Zażółć-hasło", 5, false), (account.Address, account.Login, account.Password, account.IntervalMinutes, account.UseIdle));
            Assert.Equal("abcdefghijklmnop", mapped.Gmail!.AppPassword);
            Assert.Equal(["ja@example.com", "ty@example.com"], mapped.Report!.Recipients);
            Assert.Equal(new TimeOnly(22, 30), mapped.Report.Time);
            Assert.Equal(3, mapped.LookBackDays);
            var rules = RuleSet.Compile(mapped.Rules);
            Assert.Empty(rules.Problems);
            Assert.Equal(2, rules.ActiveMessageRules.Count);
            var o2Rule = mapped.Rules.Single(r => r.DefinitionId == "sender-name-ends-with");
            Assert.Equal(("o2@o2.pl", " /o2"), (o2Rule.Parameters["address"].GetString(), o2Rule.Parameters["text"].GetString()));
            Assert.Equal(["spam.example", "inny.example"],
                mapped.Rules.Single(r => r.DefinitionId == "sender-domain-in").Parameters["domains"].EnumerateArray().Select(d => d.GetString()));

            config = await owner.CallAsync("owner_config");
            Assert.False(config.GetRawText().Contains("\"enc\"", StringComparison.Ordinal));   // bez szyfrogramów
            Assert.True(config.GetProperty("accounts")[0].GetProperty("password").GetProperty("current").GetBoolean());
            Assert.Equal("konto rodzinne", config.GetProperty("accounts")[0].GetProperty("note").GetString());

            version = (await owner.CallAsync("owner_settings_save", ("p_version", version), ("p", new JsonObject { ["gmailAddress"] = "inny@example.com" })))
                .GetProperty("version").GetInt64();
            config = await owner.CallAsync("owner_config");
            Assert.Equal(JsonValueKind.Null, config.GetProperty("settings").GetProperty("gmailPassword").ValueKind);

            version = (await owner.CallAsync("owner_rule_delete", ("p_version", version), ("p_id", blacklist.GetProperty("id").GetString())))
                .GetProperty("version").GetInt64();
            version = (await owner.CallAsync("owner_account_delete", ("p_version", version), ("p_id", accountId))).GetProperty("version").GetInt64();
            Assert.Equal(version, (await owner.CallAsync("owner_config")).GetProperty("configVersion").GetInt64());

            // Kod rejestracji z panelu i odwołanie agenta.
            var code = await owner.CallAsync("owner_agent_code", ("p_name", "rasp3"));
            Assert.StartsWith("ssk-", code.GetProperty("code").GetString());
            Assert.Equal("rasp3", (await owner.CallAsync("owner_config")).GetProperty("enrollmentCode").GetProperty("name").GetString());
            Assert.Equal(1, (await owner.CallAsync("owner_agent_revoke")).GetProperty("revoked").GetInt32());
            Assert.Equal(JsonValueKind.Null, (await owner.CallAsync("owner_config")).GetProperty("agent").ValueKind);
        }

        await ResetAsync(dataSource);
    }

    /// <summary>
    /// Import samych reguł (reguły starego programu – etap 5): nowe jako próbne, istniejące z nowymi parametrami, ale w swoim
    /// trybie; reguły spoza pliku i konta zostają; jedna wersja konfiguracji na import.
    /// </summary>
    [Fact]
    public async Task RulesOnlyImportAddsAsTestKeepsModesAndAccounts()
    {
        var admin = RequireTestProject();
        await using var dataSource = admin.CreateDataSource("simplespamkiller-tests");
        await PrepareAsync(dataSource);
        await using (var account = dataSource.CreateCommand("""
            insert into spamkiller.accounts (address) values ('a@o2.example');
            insert into spamkiller.rule_instances (id, definition_id, name, mode, parameters)
            values ('wlasna', 'subject-contains', 'Własna z panelu', 'active', '{"text": "x"}');
            """))
        {
            await account.ExecuteNonQueryAsync(Token);
        }

        var first = await CloudAdmin.ImportRulesAsync(dataSource,
            [Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" }, RuleMode.Active, id: "o2-ads"),
             Rule.Instance("sender-domain-in", new { domains = new[] { "spam.example" } }, id: "blacklist-domains")], Token);
        Assert.Equal((2, 0), (first.Added, first.Updated));
        Assert.Equal(["test", "test"], await ModesAsync("o2-ads", "blacklist-domains"));   // tryb z pliku się nie liczy

        await using (var activate = dataSource.CreateCommand("update spamkiller.rule_instances set mode = 'active' where id = 'o2-ads'"))
            await activate.ExecuteNonQueryAsync(Token);
        var again = await CloudAdmin.ImportRulesAsync(dataSource,
            [Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2.pl" }, id: "o2-ads"),
             Rule.Instance("mark-old-read", new { days = 7 }, RuleMode.Active, id: "old-unread")], Token);
        Assert.Equal((1, 1), (again.Added, again.Updated));
        Assert.Equal(first.ConfigVersion + 2, again.ConfigVersion);   // +1 za aktywację, +1 za import
        Assert.Equal(["active", "test", "active", "test"], await ModesAsync("o2-ads", "blacklist-domains", "wlasna", "old-unread"));

        var state = await CloudAdmin.StateAsync(dataSource, Token);
        Assert.Equal((1, 4), (state.Accounts, state.Rules));
        await using (var text = dataSource.CreateCommand("select parameters->>'text' from spamkiller.rule_instances where id = 'o2-ads'"))
            Assert.Equal(" /o2.pl", (string?)await text.ExecuteScalarAsync(Token));

        await ResetAsync(dataSource);

        async Task<string[]> ModesAsync(params string[] ids)
        {
            var modes = new List<string>();
            foreach (var id in ids)
            {
                await using var command = dataSource.CreateCommand("select mode from spamkiller.rule_instances where id = @id");
                command.Parameters.AddWithValue("id", id);
                modes.Add((string)(await command.ExecuteScalarAsync(Token))!);
            }

            return [.. modes];
        }
    }

    /// <summary>Funkcje public, które może wołać strona (rola authenticated) – dokładnie te.</summary>
    private static readonly string[] OwnerFunctions =
    [
        "owner_account_delete", "owner_account_save", "owner_agent_code", "owner_agent_revoke", "owner_config", "owner_info",
        "owner_rule_delete", "owner_rule_mode", "owner_rule_save", "owner_settings_save",
    ];

    internal static CloudAdminSettings RequireTestProject()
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

    /// <summary>
    /// Schemat aktualny i dane wyczyszczone. Migracja zmieniona w trakcie prac (inna suma kontrolna niż zastosowana na
    /// projekcie próbnym) – schemat i funkcje API od zera (znika też wpis właściciela – nadaj go znowu: cloud owner).
    /// </summary>
    internal static async Task PrepareAsync(NpgsqlDataSource dataSource)
    {
        var status = await MigrationRunner.StatusAsync(dataSource, Migration.Embedded(), Token);
        if (status.Changed.Count > 0 || status.Unknown.Count > 0)
        {
            await using var drop = dataSource.CreateCommand("""
                drop schema if exists spamkiller cascade;
                do $$
                declare r record;
                begin
                    for r in select p.oid::regprocedure as signature from pg_proc p
                              where p.pronamespace = 'public'::regnamespace and obj_description(p.oid, 'pg_proc') = 'simplespamkiller-api'
                    loop
                        execute 'drop function ' || r.signature;
                    end loop;
                end $$;
                """);
            await drop.ExecuteNonQueryAsync(Token);
        }

        await MigrationRunner.ApplyAsync(dataSource, Migration.Embedded(), null, Token);
        Assert.True((await MigrationRunner.StatusAsync(dataSource, Migration.Embedded(), Token)).UpToDate);
        await ResetAsync(dataSource);
    }

    internal static async Task ResetAsync(NpgsqlDataSource dataSource)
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
