using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Właściciel strony na połączeniu z bazą projektu próbnego: konto w <c>auth.users</c> (adres <c>ssk-test-…@example.com</c>)
/// i wpis w <c>spamkiller.owners</c>; funkcje <c>owner_*</c> wołane jako rola <c>authenticated</c> z żądaniami tokenu
/// (<c>request.jwt.claims</c>) tak, jak ustawia je Data API – każde wywołanie we własnej transakcji (jak żądanie HTTP).
/// Konto znika przy końcu, a pozostałości po przerwanym przebiegu – przy następnym starcie.
/// </summary>
internal sealed class OwnerSession : IAsyncDisposable
{
    private const string EmailPattern = "ssk-test-%@example.com";

    private readonly NpgsqlDataSource _dataSource;

    private OwnerSession(NpgsqlDataSource dataSource, Guid userId, string email)
    {
        _dataSource = dataSource;
        UserId = userId;
        Email = email;
    }

    public Guid UserId { get; }

    public string Email { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<OwnerSession> StartAsync(NpgsqlDataSource dataSource)
    {
        var user = Guid.NewGuid();
        var session = new OwnerSession(dataSource, user, $"ssk-test-{user:N}@example.com");
        try
        {
            await using var command = dataSource.CreateCommand("""
                delete from auth.users where email like @pattern;
                insert into auth.users (instance_id, id, aud, role, email, created_at, updated_at)
                values ('00000000-0000-0000-0000-000000000000', @u, 'authenticated', 'authenticated', @e, now(), now());
                insert into spamkiller.owners (user_id, email) values (@u, @e);
                """);
            command.Parameters.AddWithValue("pattern", EmailPattern);
            command.Parameters.AddWithValue("u", user);
            command.Parameters.AddWithValue("e", session.Email);
            await command.ExecuteNonQueryAsync(Token);
        }
        catch (PostgresException e) when (e.SqlState == "42501")
        {
            Assert.Skip("Rola postgres nie może pisać w auth.users – funkcji strony nie da się tu sprawdzić.");
        }

        return session;
    }

    /// <summary>Funkcja strony jako zalogowany właściciel z TOTP.</summary>
    public Task<JsonElement> CallAsync(string function, params (string Name, object? Value)[] args) =>
        CallCoreAsync(function, "aal2", null, "authenticated", args);

    /// <summary>Wywołanie, które musi skończyć się odmową o danym SQLSTATE.</summary>
    public Task<PostgresException> FailsAsync(string sqlState, string function, params (string Name, object? Value)[] args) =>
        FailsAsync(sqlState, function, "aal2", null, "authenticated", args);

    /// <summary>Odmowa przy innym aal, innym koncie (<paramref name="subject"/>) albo innej roli.</summary>
    public async Task<PostgresException> FailsAsync(string sqlState, string function, string aal = "aal2", Guid? subject = null,
        string role = "authenticated", params (string Name, object? Value)[] args)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => CallCoreAsync(function, aal, subject, role, args));
        Assert.True(error.SqlState == sqlState, $"{function}: oczekiwano {sqlState}, jest {error.SqlState}: {error.MessageText}");
        return error;
    }

    /// <summary>Zapytanie jako administrator zwracające tekst.</summary>
    public async Task<string> AdminScalarAsync(string sql)
    {
        await using var command = _dataSource.CreateCommand(sql);
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    public async Task<string[]> AdminListAsync(string sql) =>
        [.. JsonDocument.Parse(await AdminScalarAsync(sql)).RootElement.EnumerateArray().Select(e => e.GetString()!)];

    private async Task<JsonElement> CallCoreAsync(string function, string aal, Guid? subject, string role, (string Name, object? Value)[] args)
    {
        if (role is not ("authenticated" or "anon"))
            throw new ArgumentOutOfRangeException(nameof(role));
        await using var connection = await _dataSource.OpenConnectionAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        var claims = new JsonObject { ["sub"] = (subject ?? UserId).ToString(), ["role"] = role, ["aal"] = aal, ["email"] = Email };
        await using (var setup = new NpgsqlCommand($"select set_config('request.jwt.claims', @c, true); set local role {role};", connection, transaction))
        {
            setup.Parameters.AddWithValue("c", claims.ToJsonString());
            await setup.ExecuteNonQueryAsync(Token);
        }

        var call = $"select to_jsonb(public.{function}({string.Join(", ", args.Select(a => $"{a.Name} => @{a.Name}"))}))::text";
        await using var command = new NpgsqlCommand(call, connection, transaction);
        foreach (var (name, value) in args)
        {
            command.Parameters.Add(value switch
            {
                JsonNode node => new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = node.ToJsonString() },
                _ => new NpgsqlParameter(name, value ?? DBNull.Value),
            });
        }

        var text = (string?)await command.ExecuteScalarAsync(Token);
        await transaction.CommitAsync(Token);
        return JsonDocument.Parse(text ?? "null").RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await using var command = _dataSource.CreateCommand("delete from auth.users where id = @u");
        command.Parameters.AddWithValue("u", UserId);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }
}
