using Microsoft.Data.Sqlite;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Data;

namespace SimpleSpamKiller.Tests;

public sealed class SqliteAgentStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ssk-tests-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_directory, SqliteAgentStore.DefaultFileName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task AccountStateIsUpsertedCaseInsensitively()
    {
        var store = await SqliteAgentStore.OpenAsync(DbPath, Token);
        Assert.Null(await store.GetAccountStateAsync("konto@o2.example", Token));

        await store.SaveAccountStateAsync(new AccountState("konto@o2.example", 1478986743, 33257, "abc", Now), Token);
        await store.SaveAccountStateAsync(new AccountState("Konto@O2.example", 1478986743, 33260, "def", Now.AddMinutes(2)), Token);

        var state = await store.GetAccountStateAsync("KONTO@o2.example", Token);
        Assert.NotNull(state);
        Assert.Equal(1478986743u, state.UidValidity);
        Assert.Equal(33260u, state.LastUid);
        Assert.Equal("def", state.RulesFingerprint);
        Assert.Equal(Now.AddMinutes(2), state.UpdatedAt);
    }

    [Fact]
    public async Task ActionsAreReturnedForHalfOpenPeriodAndPruned()
    {
        var store = await SqliteAgentStore.OpenAsync(DbPath, Token);
        await store.AddActionsAsync(
        [
            new ActionRecord(Now.AddHours(-30), "a@o2.example", ActionKind.Error, Message: "stary błąd"),
            new ActionRecord(Now.AddHours(-1), "a@o2.example", ActionKind.Moved, "r1", "Reklamy o2", "Play /o2 <o2@o2.pl>", "Zażółć gęślą jaźń", Now.AddHours(-2)),
            new ActionRecord(Now.AddMinutes(-30), "a@o2.example", ActionKind.MarkedRead, "r2", "Stare", Count: 14, DryRun: true),
            new ActionRecord(Now, "a@o2.example", ActionKind.TestMatch, "r3", "Próba"),
        ], Token);

        var actions = await store.GetActionsAsync(Now.AddDays(-1), Now, Token);

        Assert.Equal([ActionKind.Moved, ActionKind.MarkedRead], actions.Select(a => a.Kind));
        var moved = actions[0];
        Assert.Equal("Zażółć gęślą jaźń", moved.Subject);
        Assert.Equal(Now.AddHours(-2), moved.Delivered);
        Assert.Equal(14, actions[1].Count);
        Assert.True(actions[1].DryRun);

        await store.PruneActionsAsync(Now.AddDays(-1), Token);
        Assert.Equal(3, (await store.GetActionsAsync(DateTimeOffset.MinValue.AddYears(1), Now.AddDays(1), Token)).Count);
    }

    [Fact]
    public async Task LastReportIsTheLatestDayAndSurvivesReopen()
    {
        var store = await SqliteAgentStore.OpenAsync(DbPath, Token);
        Assert.Null(await store.GetLastReportAsync(Token));
        await store.SaveReportAsync(new SentReport(new DateOnly(2026, 12, 7), Now.AddDays(-2), Now.AddDays(-1), Now.AddDays(-1)), Token);
        await store.SaveReportAsync(new SentReport(new DateOnly(2026, 12, 8), Now.AddDays(-1), Now, Now), Token);

        var reopened = await SqliteAgentStore.OpenAsync(DbPath, Token);
        var last = await reopened.GetLastReportAsync(Token);

        Assert.Equal(new SentReport(new DateOnly(2026, 12, 8), Now.AddDays(-1), Now, Now), last);
    }

    [Fact]
    public async Task NewerSchemaIsRefused()
    {
        await SqliteAgentStore.OpenAsync(DbPath, Token);
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = $"pragma user_version = {SqliteAgentStore.SchemaVersion + 1}";
            await command.ExecuteNonQueryAsync(Token);
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => SqliteAgentStore.OpenAsync(DbPath, Token));
        Assert.Contains("nowszy schemat", error.Message);
    }
}
