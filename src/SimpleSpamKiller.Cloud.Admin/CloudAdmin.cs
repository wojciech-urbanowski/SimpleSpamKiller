using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using SimpleSpamKiller.Core.Cloud;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Cloud.Admin;

/// <summary>Aktywny agent w chmurze.</summary>
public sealed record CloudAgentInfo(
    string Name,
    string PublicKey,
    string KeyFingerprint,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    string? Version,
    long? ConfigVersionSeen,
    string? StatusJson);

/// <summary>Stan chmury dla <c>cloud status</c>.</summary>
public sealed record CloudState(long ConfigVersion, int PollMinutes, int Accounts, int Rules, string? CatalogHash, CloudAgentInfo? Agent);

/// <summary>Wynik importu.</summary>
public sealed record ImportResult(int Accounts, int Rules, bool Gmail, long ConfigVersion, string KeyFingerprint);

/// <summary>Wynik importu samych reguł: nowe (próbne) i zaktualizowane (tryb bez zmian).</summary>
public sealed record RulesImportResult(int Added, int Updated, long ConfigVersion);

/// <summary>Operacje właściciela przez połączenie z bazą (hasło bazy) – polecenia <c>simplespamkiller cloud …</c>.</summary>
public static partial class CloudAdmin
{
    public static async Task<string> AddOwnerAsync(NpgsqlDataSource dataSource, string email, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("select spamkiller.admin_owner_add(@e)::text");
        command.Parameters.AddWithValue("e", email);
        using var result = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
        return result.RootElement.GetProperty("email").GetString()!;
    }

    /// <summary>Jednorazowy kod rejestracji agenta (ważny <paramref name="hours"/> godzin).</summary>
    public static async Task<string> CreateEnrollmentCodeAsync(NpgsqlDataSource dataSource, string agentName, int hours,
        CancellationToken cancellationToken)
    {
        if (!AgentName().IsMatch(agentName))
            throw new ArgumentException("Nazwa agenta: małe litery, cyfry, - i _ (do 40 znaków), np. rasp3.", nameof(agentName));
        await using var command = dataSource.CreateCommand("select spamkiller.admin_enrollment_code(@n, @h)");
        command.Parameters.AddWithValue("n", agentName);
        command.Parameters.AddWithValue("h", hours);
        return (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public static async Task<CloudAgentInfo?> ActiveAgentAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            select name, public_key, key_fingerprint, created_at, last_seen_at, agent_version, config_version_seen, status::text
              from spamkiller.agents where revoked_at is null order by created_at desc limit 1
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new CloudAgentInfo(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    public static async Task<CloudState> StateAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            select s.config_version, s.poll_minutes,
                   (select count(*) from spamkiller.accounts)::int,
                   (select count(*) from spamkiller.rule_instances)::int,
                   (select hash from spamkiller.catalog where id = 1)
              from spamkiller.settings s where s.id = 1
            """);
        long version;
        int poll, accounts, rules;
        string? catalog;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            (version, poll, accounts, rules, catalog) = (reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4));
        }

        return new CloudState(version, poll, accounts, rules, catalog, await ActiveAgentAsync(dataSource, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Sprawdza plik przed importem: reguły bez problemów, identyfikatory zgodne z chmurą, hasła mieszczą się w szyfrogramie.
    /// Zwraca listę błędów (pusta = można importować).
    /// </summary>
    public static IReadOnlyList<string> Validate(AgentConfig config)
    {
        var errors = new List<string>();
        errors.AddRange(RuleSet.Compile(config.Rules).Problems.Select(p => p.Message));
        errors.AddRange(config.Rules.Where(r => !RuleId().IsMatch(r.Id))
            .Select(r => $"Reguła „{r.Name}”: identyfikator „{r.Id}” – dozwolone małe litery, cyfry, - i _ (do 64 znaków)."));
        errors.AddRange(config.Accounts.Where(a => System.Text.Encoding.UTF8.GetByteCount(a.Password) > AgentKeys.MaxPlaintextBytes)
            .Select(a => $"Konto {a.Address}: hasło dłuższe niż {AgentKeys.MaxPlaintextBytes} bajtów."));
        return errors;
    }

    /// <summary>
    /// Zastępuje konfigurację w chmurze zawartością pliku: ustawienia, konta (hasła szyfrowane kluczem publicznym aktywnego
    /// agenta) i reguły; konta i reguły spoza pliku są usuwane. Jedna transakcja.
    /// </summary>
    public static async Task<ImportResult> ImportAsync(NpgsqlDataSource dataSource, AgentConfig config, CancellationToken cancellationToken)
    {
        if (Validate(config) is { Count: > 0 } errors)
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        var agent = await ActiveAgentAsync(dataSource, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("W chmurze nie ma zarejestrowanego agenta – hasła szyfruje się jego kluczem: najpierw " +
                "cloud agent-code i enroll na Raspberry Pi.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var settings = new NpgsqlCommand("""
            update spamkiller.settings set look_back_days = @days, report_time = @time, report_time_zone = @zone,
                   report_recipients = @recipients, gmail_address = @gmail,
                   gmail_password_enc = @gmailEnc, gmail_password_key = @gmailKey,
                   gmail_password_set_at = case when @gmail is null then null else now() end
             where id = 1
            """, connection, transaction))
        {
            settings.Parameters.AddWithValue("days", config.LookBackDays);
            settings.Parameters.AddWithValue("time", (config.Report?.Time ?? ReportConfig.DefaultTime).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            settings.Parameters.AddWithValue("zone", config.Report?.TimeZoneId ?? ReportConfig.DefaultTimeZoneId);
            settings.Parameters.AddWithValue("recipients", (config.Report?.Recipients ?? []).ToArray());
            settings.Parameters.Add(new NpgsqlParameter("gmail", NpgsqlDbType.Text) { Value = (object?)config.Gmail?.Address ?? DBNull.Value });
            settings.Parameters.Add(new NpgsqlParameter("gmailEnc", NpgsqlDbType.Text)
            {
                Value = config.Gmail is null ? DBNull.Value : AgentKeys.Encrypt(agent.PublicKey, config.Gmail.AppPassword),
            });
            settings.Parameters.Add(new NpgsqlParameter("gmailKey", NpgsqlDbType.Text) { Value = config.Gmail is null ? DBNull.Value : agent.KeyFingerprint });
            await settings.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var sort = 0;
        foreach (var account in config.Accounts)
        {
            await using var upsert = new NpgsqlCommand("""
                insert into spamkiller.accounts (address, login, provider, enabled, interval_minutes, use_idle, spam_folder,
                                                 password_enc, password_key, password_set_at, sort, updated_at)
                values (@address, @login, @provider, @enabled, @interval, @idle, @spam, @enc, @key, now(), @sort, now())
                on conflict (lower(address)) do update set
                    address = excluded.address, login = excluded.login, provider = excluded.provider, enabled = excluded.enabled,
                    interval_minutes = excluded.interval_minutes, use_idle = excluded.use_idle, spam_folder = excluded.spam_folder,
                    password_enc = excluded.password_enc, password_key = excluded.password_key,
                    password_set_at = excluded.password_set_at, sort = excluded.sort, updated_at = now()
                """, connection, transaction);
            upsert.Parameters.AddWithValue("address", account.Address);
            upsert.Parameters.Add(new NpgsqlParameter("login", NpgsqlDbType.Text) { Value = (object?)account.Login ?? DBNull.Value });
            upsert.Parameters.AddWithValue("provider", account.ProviderId);
            upsert.Parameters.AddWithValue("enabled", account.Enabled);
            upsert.Parameters.AddWithValue("interval", account.IntervalMinutes);
            upsert.Parameters.AddWithValue("idle", account.UseIdle);
            upsert.Parameters.Add(new NpgsqlParameter("spam", NpgsqlDbType.Text) { Value = (object?)account.SpamFolder ?? DBNull.Value });
            upsert.Parameters.AddWithValue("enc", AgentKeys.Encrypt(agent.PublicKey, account.Password));
            upsert.Parameters.AddWithValue("key", agent.KeyFingerprint);
            upsert.Parameters.AddWithValue("sort", sort++);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var delete = new NpgsqlCommand("delete from spamkiller.accounts where not (lower(address) = any(@addresses))", connection, transaction))
        {
            delete.Parameters.AddWithValue("addresses", config.Accounts.Select(a => a.Address.ToLowerInvariant()).ToArray());
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        sort = 0;
        foreach (var rule in config.Rules)
        {
            await using var upsert = new NpgsqlCommand("""
                insert into spamkiller.rule_instances (id, definition_id, name, mode, parameters, sort, updated_at)
                values (@id, @definition, @name, @mode, @parameters, @sort, now())
                on conflict (id) do update set definition_id = excluded.definition_id, name = excluded.name, mode = excluded.mode,
                    parameters = excluded.parameters, sort = excluded.sort, updated_at = now()
                """, connection, transaction);
            upsert.Parameters.AddWithValue("id", rule.Id);
            upsert.Parameters.AddWithValue("definition", rule.DefinitionId);
            upsert.Parameters.AddWithValue("name", rule.Name);
            upsert.Parameters.AddWithValue("mode", rule.Mode switch { RuleMode.Active => "active", RuleMode.Test => "test", _ => "off" });
            upsert.Parameters.Add(new NpgsqlParameter("parameters", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(rule.Parameters) });
            upsert.Parameters.AddWithValue("sort", sort++);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var delete = new NpgsqlCommand("delete from spamkiller.rule_instances where not (id = any(@ids))", connection, transaction))
        {
            delete.Parameters.AddWithValue("ids", config.Rules.Select(r => r.Id).ToArray());
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        long version;
        await using (var read = new NpgsqlCommand("select config_version from spamkiller.settings where id = 1", connection, transaction))
            version = (long)(await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ImportResult(config.Accounts.Count, config.Rules.Count, config.Gmail is not null, version, agent.KeyFingerprint);
    }

    /// <summary>Sprawdza reguły przed importem samych reguł (definicje i parametry jak w programie, identyfikatory jak w chmurze).</summary>
    public static IReadOnlyList<string> ValidateRules(IReadOnlyList<RuleInstanceConfig> rules)
    {
        var errors = new List<string>();
        if (rules.Count == 0)
            errors.Add("Plik nie ma reguł (sekcja „rules”).");
        errors.AddRange(RuleSet.Compile(rules).Problems.Select(p => p.Message));
        errors.AddRange(rules.Where(r => !RuleId().IsMatch(r.Id))
            .Select(r => $"Reguła „{r.Name}”: identyfikator „{r.Id}” – dozwolone małe litery, cyfry, - i _ (do 64 znaków)."));
        return errors;
    }

    /// <summary>Identyfikatory reguł, które już są w chmurze (plan importu samych reguł).</summary>
    public static async Task<IReadOnlySet<string>> RuleIdsAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("select id from spamkiller.rule_instances");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            ids.Add(reader.GetString(0));
        return ids;
    }

    /// <summary>
    /// Import samych reguł (np. reguł starego programu – ROADMAP, etap 5): nowe dochodzą w trybie <b>próbnym</b> (jak nowa
    /// reguła z panelu – decyzja z 2026-12-08), istniejące o tym samym identyfikatorze dostają nazwę, definicję i parametry
    /// z pliku, ale tryb zostaje (ponowny import nie cofa reguły aktywnej do próbnej). Reguły spoza pliku, konta i ustawienia –
    /// bez zmian. Jedna transakcja, jedna nowa wersja konfiguracji.
    /// </summary>
    public static async Task<RulesImportResult> ImportRulesAsync(NpgsqlDataSource dataSource, IReadOnlyList<RuleInstanceConfig> rules,
        CancellationToken cancellationToken)
    {
        if (ValidateRules(rules) is { Count: > 0 } errors)
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        int added = 0, updated = 0;
        foreach (var rule in rules)
        {
            await using var upsert = new NpgsqlCommand("""
                insert into spamkiller.rule_instances (id, definition_id, name, mode, parameters, sort, updated_at)
                values (@id, @definition, @name, 'test', @parameters,
                        coalesce((select max(sort) + 1 from spamkiller.rule_instances), 0), now())
                on conflict (id) do update set definition_id = excluded.definition_id, name = excluded.name,
                    parameters = excluded.parameters, updated_at = now()
                returning (xmax = 0)
                """, connection, transaction);
            upsert.Parameters.AddWithValue("id", rule.Id);
            upsert.Parameters.AddWithValue("definition", rule.DefinitionId);
            upsert.Parameters.AddWithValue("name", rule.Name);
            upsert.Parameters.Add(new NpgsqlParameter("parameters", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(rule.Parameters) });
            if ((bool)(await upsert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
                added++;
            else
                updated++;
        }

        long version;
        await using (var read = new NpgsqlCommand("select config_version from spamkiller.settings where id = 1", connection, transaction))
            version = (long)(await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RulesImportResult(added, updated, version);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,39}$")]
    private static partial Regex AgentName();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex RuleId();
}
