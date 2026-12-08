using System.Globalization;
using Microsoft.Data.Sqlite;
using SimpleSpamKiller.Core.Agent;

namespace SimpleSpamKiller.Data;

/// <summary>
/// Lokalna baza agenta (SQLite, WAL). Czasy zapisane jako tekst UTC w stałym formacie – porównania tekstowe są
/// porównaniami czasu. Schemat w <see cref="SchemaVersion"/> (<c>PRAGMA user_version</c>).
/// </summary>
public sealed class SqliteAgentStore : IAgentStore
{
    public const string DefaultFileName = "simplespamkiller.db";

    public const int SchemaVersion = 1;

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    private readonly string _connectionString;

    private SqliteAgentStore(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        Path = path;
    }

    public string Path { get; }

    /// <summary>Otwiera (i w razie potrzeby zakłada) bazę.</summary>
    public static async Task<SqliteAgentStore> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var store = new SqliteAgentStore(path);
        await using var connection = await store.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var version = Convert.ToInt32(await Scalar(connection, "pragma user_version", cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidOperationException($"Baza {path} ma nowszy schemat ({version}) niż ten program ({SchemaVersion}).");
        await Execute(connection, "pragma journal_mode = wal", cancellationToken).ConfigureAwait(false);
        if (version < 1)
        {
            await Execute(connection, """
                create table if not exists account_state (
                    address text primary key collate nocase,
                    uid_validity integer not null,
                    last_uid integer not null,
                    rules_fingerprint text not null,
                    updated_at text not null);
                create table if not exists actions (
                    id integer primary key autoincrement,
                    at text not null,
                    account text not null,
                    kind text not null,
                    rule_id text,
                    rule_name text,
                    sender text,
                    subject text,
                    delivered text,
                    count integer not null default 1,
                    message text,
                    dry_run integer not null default 0);
                create index if not exists actions_at on actions(at);
                create table if not exists reports (
                    day text primary key,
                    period_start text not null,
                    period_end text not null,
                    sent_at text not null);
                pragma user_version = 1;
                """, cancellationToken).ConfigureAwait(false);
        }

        return store;
    }

    public async Task<AccountState?> GetAccountStateAsync(string address, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection,
            "select address, uid_validity, last_uid, rules_fingerprint, updated_at from account_state where address = $address",
            ("$address", address));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new AccountState(
            reader.GetString(0), (uint)reader.GetInt64(1), (uint)reader.GetInt64(2), reader.GetString(3), ParseTime(reader.GetString(4)));
    }

    public async Task SaveAccountStateAsync(AccountState state, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, """
            insert into account_state (address, uid_validity, last_uid, rules_fingerprint, updated_at)
            values ($address, $validity, $last, $fingerprint, $updated)
            on conflict(address) do update set uid_validity = excluded.uid_validity, last_uid = excluded.last_uid,
                rules_fingerprint = excluded.rules_fingerprint, updated_at = excluded.updated_at
            """,
            ("$address", state.Address), ("$validity", (long)state.UidValidity), ("$last", (long)state.LastUid),
            ("$fingerprint", state.RulesFingerprint), ("$updated", FormatTime(state.UpdatedAt)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddActionsAsync(IReadOnlyCollection<ActionRecord> actions, CancellationToken cancellationToken)
    {
        if (actions.Count == 0)
            return;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var action in actions)
        {
            await using var command = Command(connection, """
                insert into actions (at, account, kind, rule_id, rule_name, sender, subject, delivered, count, message, dry_run)
                values ($at, $account, $kind, $ruleId, $ruleName, $sender, $subject, $delivered, $count, $message, $dryRun)
                """,
                ("$at", FormatTime(action.At)), ("$account", action.Account), ("$kind", action.Kind.ToString()),
                ("$ruleId", action.RuleId), ("$ruleName", action.RuleName), ("$sender", action.Sender), ("$subject", action.Subject),
                ("$delivered", action.Delivered is { } delivered ? FormatTime(delivered) : null), ("$count", action.Count),
                ("$message", action.Message), ("$dryRun", action.DryRun ? 1 : 0));
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ActionRecord>> GetActionsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, """
            select at, account, kind, rule_id, rule_name, sender, subject, delivered, count, message, dry_run
            from actions where at >= $from and at < $to order by at, id
            """,
            ("$from", FormatTime(from)), ("$to", FormatTime(to)));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var actions = new List<ActionRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!Enum.TryParse<ActionKind>(reader.GetString(2), out var kind))
                continue;
            actions.Add(new ActionRecord(
                ParseTime(reader.GetString(0)),
                reader.GetString(1),
                kind,
                Text(reader, 3),
                Text(reader, 4),
                Text(reader, 5),
                Text(reader, 6),
                Text(reader, 7) is { } delivered ? ParseTime(delivered) : null,
                reader.GetInt32(8),
                Text(reader, 9),
                reader.GetInt32(10) != 0));
        }

        return actions;
    }

    public async Task<SentReport?> GetLastReportAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, "select day, period_start, period_end, sent_at from reports order by day desc limit 1");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new SentReport(
            DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            ParseTime(reader.GetString(1)),
            ParseTime(reader.GetString(2)),
            ParseTime(reader.GetString(3)));
    }

    public async Task SaveReportAsync(SentReport report, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, """
            insert or replace into reports (day, period_start, period_end, sent_at) values ($day, $start, $end, $sent)
            """,
            ("$day", report.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$start", FormatTime(report.PeriodStart)),
            ("$end", FormatTime(report.PeriodEnd)), ("$sent", FormatTime(report.SentAt)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PruneActionsAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, "delete from actions where at < $before", ("$before", FormatTime(before)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static async Task Execute(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, sql);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object?> Scalar(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, sql);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string? Text(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static string FormatTime(DateTimeOffset time) => time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.ParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
