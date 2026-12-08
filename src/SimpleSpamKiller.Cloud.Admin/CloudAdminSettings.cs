using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace SimpleSpamKiller.Cloud.Admin;

/// <summary>
/// Dane administratora projektu Supabase z pliku administratora (wzór: <c>examples/cloud-admin.json</c>). Zawiera
/// sekrety, więc <see cref="ToString"/> pokazuje tylko id projektu. Wzorzec z Glebosaurusa.
/// </summary>
public sealed partial class CloudAdminSettings
{
    /// <summary>Pooler sesji Supabase dla regionu Central EU (Frankfurt) – IPv4 (połączenie bezpośrednie ma tylko IPv6).</summary>
    public const string DefaultDatabaseHost = "aws-1-eu-central-1.pooler.supabase.com";

    public required Uri Url { get; init; }

    public required string ProjectRef { get; init; }

    public string? PublishableKey { get; init; }

    public string? SecretKey { get; init; }

    public required string DatabasePassword { get; init; }

    public string DatabaseHost { get; init; } = DefaultDatabaseHost;

    public override string ToString() => $"projekt Supabase {ProjectRef}";

    public static CloudAdminSettings Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var name = Path.GetFileName(path);
        if (!document.RootElement.TryGetProperty("supabase", out var supabase) || supabase.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{name}: brak sekcji „supabase”.");

        string? Text(string property) =>
            supabase.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
                ? text.Trim() : null;

        var url = Text("url") ?? throw new InvalidDataException($"{name}: brak supabase.url.");
        if (!Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || ProjectHost().Match(uri.Host) is not { Success: true } match || uri.AbsolutePath != "/")
            throw new InvalidDataException($"{name}: supabase.url musi mieć postać https://<id projektu>.supabase.co.");

        return new CloudAdminSettings
        {
            Url = uri,
            ProjectRef = match.Groups[1].Value,
            PublishableKey = Text("publishableKey"),
            SecretKey = Text("secretKey"),
            DatabasePassword = Text("databasePassword") ?? throw new InvalidDataException($"{name}: brak supabase.databasePassword."),
            DatabaseHost = Text("databaseHost") ?? DefaultDatabaseHost,
        };
    }

    /// <summary>
    /// Połączenia z bazą jako <c>postgres</c> przez pooler sesji, zawsze z pełnym sprawdzeniem serwera (VerifyFull) względem
    /// certyfikatu głównego Supabase wbudowanego w bibliotekę – hasła bazy nie wolno wysłać serwerowi o niesprawdzonej
    /// tożsamości.
    /// </summary>
    public NpgsqlDataSource CreateDataSource(string applicationName = "simplespamkiller-admin")
    {
        var builder = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder
        {
            Host = DatabaseHost,
            Port = 5432,
            Username = "postgres." + ProjectRef,
            Password = DatabasePassword,
            Database = "postgres",
            SslMode = SslMode.VerifyFull,
            Timeout = 15,
            CommandTimeout = 60,
            ApplicationName = applicationName,
            MaxPoolSize = 4,
        }.ConnectionString);
        builder.UseRootCertificate(SupabaseRootCertificate.Load());
        return builder.Build();
    }

    [GeneratedRegex("^([a-z0-9]{20})\\.supabase\\.co$")]
    private static partial Regex ProjectHost();
}

/// <summary>
/// Certyfikat główny Supabase („Supabase Root 2021 CA”, ważny do 2031-04-26) – publiczny, ten sam co w Glebosaurusie
/// (<c>supabase/prod-ca-2021.crt</c>), wbudowany w bibliotekę. Odcisk zapisany na stałe, żeby podmiana pliku nie przeszła
/// niezauważona.
/// </summary>
public static class SupabaseRootCertificate
{
    public const string Sha256Thumbprint = "807025AD50D4ED219D2C9C7D299C004F824EB00CF7F65AFEF607D07B72E6CAFA";

    public static X509Certificate2 Load()
    {
        using var stream = typeof(SupabaseRootCertificate).Assembly.GetManifestResourceStream("SimpleSpamKiller.Supabase.prod-ca-2021.crt")
            ?? throw new InvalidOperationException("Brak wbudowanego certyfikatu głównego Supabase.");
        using var reader = new StreamReader(stream);
        var certificate = X509Certificate2.CreateFromPem(reader.ReadToEnd());
        var thumbprint = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
        if (thumbprint != Sha256Thumbprint)
            throw new InvalidOperationException($"Certyfikat główny Supabase ma nieoczekiwany odcisk {thumbprint}.");
        return certificate;
    }
}
