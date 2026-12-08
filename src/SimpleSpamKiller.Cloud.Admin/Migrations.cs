using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace SimpleSpamKiller.Cloud.Admin;

/// <summary>Migracja schematu z <c>supabase/migrations/&lt;wersja&gt;_&lt;nazwa&gt;.sql</c> (nazwy jak w Supabase CLI).</summary>
public sealed record Migration(string Version, string Name, string Sql)
{
    /// <summary>SHA-256 treści (bez znaczenia końców linii) – zastosowanej migracji nie wolno później zmieniać.</summary>
    public string Checksum => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Sql.ReplaceLineEndings("\n"))));

    /// <summary>Migracje wbudowane w bibliotekę, od najstarszej.</summary>
    public static IReadOnlyList<Migration> Embedded()
    {
        const string prefix = "SimpleSpamKiller.Migrations.";
        var assembly = typeof(Migration).Assembly;
        var result = new List<Migration>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var fileName = resource[prefix.Length..];
            var underscore = fileName.IndexOf('_', StringComparison.Ordinal);
            if (underscore != 14 || !fileName.EndsWith(".sql", StringComparison.Ordinal) || !fileName[..14].All(char.IsAsciiDigit))
                throw new InvalidDataException($"Migracja {fileName}: nazwa musi mieć postać RRRRMMDDGGMMSS_nazwa.sql.");
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            result.Add(new Migration(fileName[..14], fileName[15..^4], reader.ReadToEnd()));
        }

        return [.. result.OrderBy(m => m.Version, StringComparer.Ordinal)];
    }
}

/// <summary>Stan migracji w bazie względem wbudowanych w program.</summary>
/// <param name="Changed">Zastosowane, ale o innej treści niż w programie – stop, zmiany schematu idą nową migracją.</param>
/// <param name="Unknown">Zastosowane w bazie, a nieznane programowi (nowsza wersja programu je zastosowała).</param>
public sealed record MigrationStatus(
    IReadOnlyList<Migration> Applied,
    IReadOnlyList<Migration> Pending,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Unknown)
{
    public bool UpToDate => Pending.Count == 0 && Changed.Count == 0 && Unknown.Count == 0;
}

/// <summary>
/// Stosuje brakujące migracje po kolei, każdą w osobnej transakcji, pod blokadą doradczą. Zastosowane są w
/// <c>spamkiller.schema_migrations</c> z sumą kontrolną; zmieniona treść już zastosowanej migracji zatrzymuje wszystko.
/// </summary>
public static class MigrationRunner
{
    private const long AdvisoryLockKey = 0x7370616D_6B696C6C; // „spamkill”

    public static async Task<MigrationStatus> StatusAsync(NpgsqlDataSource dataSource, IReadOnlyList<Migration> migrations,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var applied = await AppliedAsync(connection, cancellationToken).ConfigureAwait(false);
        var known = migrations.Select(m => m.Version).ToHashSet(StringComparer.Ordinal);
        return new MigrationStatus(
            [.. migrations.Where(m => applied.TryGetValue(m.Version, out var checksum) && checksum == m.Checksum)],
            [.. migrations.Where(m => !applied.ContainsKey(m.Version))],
            [.. migrations.Where(m => applied.TryGetValue(m.Version, out var checksum) && checksum != m.Checksum).Select(m => m.Version)],
            [.. applied.Keys.Where(v => !known.Contains(v)).Order(StringComparer.Ordinal)]);
    }

    public static async Task<IReadOnlyList<Migration>> ApplyAsync(NpgsqlDataSource dataSource, IReadOnlyList<Migration> migrations,
        Action<string>? log, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, $"select pg_advisory_lock({AdvisoryLockKey})", cancellationToken).ConfigureAwait(false);
        try
        {
            await ExecuteAsync(connection, """
                create schema if not exists spamkiller;
                create table if not exists spamkiller.schema_migrations (
                    version    text primary key,
                    name       text not null,
                    checksum   text not null,
                    applied_at timestamptz not null default now()
                );
                alter table spamkiller.schema_migrations enable row level security;
                revoke all on spamkiller.schema_migrations from public, anon, authenticated, service_role;
                """, cancellationToken).ConfigureAwait(false);

            var applied = await AppliedAsync(connection, cancellationToken).ConfigureAwait(false);
            var known = migrations.Select(m => m.Version).ToHashSet(StringComparer.Ordinal);
            if (applied.Keys.FirstOrDefault(v => !known.Contains(v)) is { } unknown)
                throw new InvalidOperationException($"Baza ma migrację {unknown}, której ten program nie zna – jest nowsza wersja programu?");

            var done = new List<Migration>();
            foreach (var migration in migrations)
            {
                if (applied.TryGetValue(migration.Version, out var checksum))
                {
                    if (checksum != migration.Checksum)
                        throw new InvalidOperationException(
                            $"Migracja {migration.Version}_{migration.Name} różni się od zastosowanej w bazie – zmiany schematu idą nową migracją.");
                    continue;
                }

                log?.Invoke($"Migracja {migration.Version}_{migration.Name}…");
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (var command = new NpgsqlCommand(migration.Sql, connection, transaction))
                {
                    command.CommandTimeout = 300;
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using (var record = new NpgsqlCommand(
                    "insert into spamkiller.schema_migrations (version, name, checksum) values (@v, @n, @c)", connection, transaction))
                {
                    record.Parameters.AddWithValue("v", migration.Version);
                    record.Parameters.AddWithValue("n", migration.Name);
                    record.Parameters.AddWithValue("c", migration.Checksum);
                    await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                done.Add(migration);
            }

            // Data API (PostgREST) odświeża opis schematu sam po DDL; powiadomienie przyspiesza to po migracji.
            if (done.Count > 0)
                await ExecuteAsync(connection, "notify pgrst, 'reload schema'", cancellationToken).ConfigureAwait(false);
            return done;
        }
        finally
        {
            await ExecuteAsync(connection, $"select pg_advisory_unlock({AdvisoryLockKey})", CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<Dictionary<string, string>> AppliedAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var exists = new NpgsqlCommand("select to_regclass('spamkiller.schema_migrations') is not null", connection))
        {
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
                return applied;
        }

        await using var command = new NpgsqlCommand("select version, checksum from spamkiller.schema_migrations", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            applied[reader.GetString(0)] = reader.GetString(1);
        return applied;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
