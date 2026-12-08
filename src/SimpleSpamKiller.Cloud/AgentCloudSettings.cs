using System.Text.Json;
using System.Text.RegularExpressions;
using SimpleSpamKiller.Core.Cloud;

namespace SimpleSpamKiller.Cloud;

/// <summary>
/// Sekcja <c>cloud</c> pliku agenta (wzór: <c>examples/agent.json</c>): adres projektu i klucz publikowalny (nie są
/// sekretem) oraz ścieżki plików agenta – domyślnie obok pliku agenta.
/// </summary>
public sealed partial class AgentCloudSettings
{
    public const string DefaultTokenFile = "simplespamkiller.token";
    public const string DefaultKeyFile = "simplespamkiller-key.pem";
    public const string DefaultCacheFile = "simplespamkiller-cloud-config.json";

    public required Uri Url { get; init; }

    public required string PublishableKey { get; init; }

    public required string TokenPath { get; init; }

    public required string KeyPath { get; init; }

    public required string CachePath { get; init; }

    /// <summary>Czy plik ma sekcję <c>cloud</c> (inaczej to lokalny plik konfiguracji z kontami i regułami).</summary>
    public static bool HasCloudSection(string path)
    {
        using var document = Parse(path);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("cloud", out _);
    }

    public static AgentCloudSettings Load(string path)
    {
        using var document = Parse(path);
        var name = Path.GetFileName(path);
        if (!document.RootElement.TryGetProperty("cloud", out var cloud) || cloud.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{name}: brak sekcji „cloud”.");

        string? Text(string property) =>
            cloud.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
                ? text.Trim() : null;

        var url = Text("url") ?? throw new InvalidDataException($"{name}: brak cloud.url.");
        if (!Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !ProjectHost().IsMatch(uri.Host))
            throw new InvalidDataException($"{name}: cloud.url musi mieć postać https://<id projektu>.supabase.co.");
        var key = Text("publishableKey") ?? throw new InvalidDataException($"{name}: brak cloud.publishableKey.");
        if (key.StartsWith("sb_secret_", StringComparison.Ordinal))
            throw new InvalidDataException($"{name}: cloud.publishableKey to klucz TAJNY – na agencie tylko klucz publikowalny (sb_publishable_…).");

        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string Resolve(string property, string fallback) => Path.GetFullPath(Path.Combine(directory, Text(property) ?? fallback));
        return new AgentCloudSettings
        {
            Url = uri,
            PublishableKey = key,
            TokenPath = Resolve("tokenFile", DefaultTokenFile),
            KeyPath = Resolve("keyFile", DefaultKeyFile),
            CachePath = Resolve("configCacheFile", DefaultCacheFile),
        };
    }

    public override string ToString() => Url.Host;

    private static JsonDocument Parse(string path) =>
        JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    [GeneratedRegex("^[a-z0-9]{20}\\.supabase\\.co$")]
    private static partial Regex ProjectHost();
}

/// <summary>Pliki sekretów agenta (token, klucz prywatny) i kopia konfiguracji – na Linuksie z prawami 600.</summary>
public static class AgentFiles
{
    public static void WriteSecret(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
        using (var writer = new StreamWriter(stream))
            writer.Write(content);
        File.Move(temporary, path, overwrite: true);
    }

    public static string? ReadToken(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;

    public static AgentKeyPair? ReadKey(string path) => File.Exists(path) ? AgentKeyPair.FromPem(File.ReadAllText(path)) : null;
}

/// <summary>Kopia ostatniej konfiguracji z chmury (JSON, hasła tylko jako szyfrogram) – plik 600.</summary>
public sealed class FileCloudConfigCache(string path) : ICloudConfigCache
{
    public async Task<CloudConfigDocument?> LoadAsync(CancellationToken cancellationToken) =>
        File.Exists(path) ? CloudConfigDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)) : null;

    public Task SaveAsync(CloudConfigDocument document, CancellationToken cancellationToken)
    {
        AgentFiles.WriteSecret(path, document.ToJson());
        return Task.CompletedTask;
    }
}
