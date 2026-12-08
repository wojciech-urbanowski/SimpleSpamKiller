using System.Text.Json;
using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Konto testowe do prób na żywo: <c>local/test-account.json</c> (wzór: <c>examples/test-account.json</c>). Dane konta nigdy
/// nie trafiają do repozytorium ani do wyniku testów.
/// </summary>
internal static class TestAccount
{
    public const string LocalPath = "local/test-account.json";

    public static AccountConfig Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var login = root.TryGetProperty("login", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
        return new AccountConfig(
            root.GetProperty("address").GetString()!,
            login,
            root.GetProperty("password").GetString()!,
            root.GetProperty("provider").GetString()!);
    }

    /// <summary>Ścieżka do <c>local/test-account.json</c>, gdy jest; inaczej null.</summary>
    public static string? FindLocal()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SimpleSpamKiller.slnx")))
            {
                var path = Path.Combine(dir.FullName, LocalPath);
                return File.Exists(path) ? path : null;
            }
        }

        return null;
    }
}
