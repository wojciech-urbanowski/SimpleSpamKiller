#:sdk Microsoft.NET.Sdk.Web
#:property TargetFramework=net11.0
#:property PublishAot=false
#:project ../src/SimpleSpamKiller.Cloud.Admin/SimpleSpamKiller.Cloud.Admin.csproj

// Podgląd panelu (web/) na PRAWDZIWYCH funkcjach SQL próbnego projektu Supabase – bez prawdziwego logowania (wzorzec z
// Glebosaurusa). Tylko local/cloud-admin.test.json; odmawia, gdy wskazuje ten sam projekt co local/cloud-admin.json.
//
//   dotnet run tools/web-preview.cs -- seed    czyści dane SimpleSpamKillera w próbnym projekcie (jak testy SQL) i wgrywa
//                                              dane pokazowe: agent z kluczem (prywatny: local/preview/agent-key.pem) i
//                                              stanem, 3 konta, 5 reguł, raport z nadawcą; właściciel wlasciciel@example.com
//   dotnet run tools/web-preview.cs -- serve   [--port 8482] [--no-totp]
//       http://127.0.0.1:PORT/#url=http%3A%2F%2F127.0.0.1%3APORT&key=sb_publishable_podglad
//       pliki web/ prosto z repozytorium (bez pamięci podręcznej), udawane Supabase Auth (wlasciciel@example.com, hasło
//       „podglad”, kod TOTP 123456; --no-totp – konto bez TOTP, czyli dodanie TOTP przy logowaniu), a /rest/v1/rpc/* –
//       funkcje public.* w bazie jak w PostgREST: rola authenticated z żądaniami tokenu, dopasowanie po nazwach
//       argumentów, transakcja tylko do odczytu dla funkcji STABLE, kody HTTP błędów jak w PostgREST (PT409 → 409).
//       Różnica: bez pg_safeupdate (pilnuje go test EveryUpdateAndDeleteInMigrationsHasWhere).
//   dotnet run tools/web-preview.cs -- passwords   odszyfrowuje kluczem z local/preview/agent-key.pem hasła zapisane w
//       próbnym projekcie i mówi tylko, czy się udało (sprawdzenie szyfrowania w przeglądarce; hasła są pokazowe)
//   dotnet run tools/web-preview.cs -- reset   czyści dane SimpleSpamKillera w próbnym projekcie i usuwa właściciela
//       pokazowego (konto wlasciciel@example.com w Auth); inni właściciele zostają
//   dotnet run tools/web-preview.cs -- static  [--port 8483]
//       same pliki web/ na loopbacku – do prawdziwego logowania (Supabase Auth, TOTP) bez GitHub Pages; odnośnik:
//       simplespamkiller cloud web-link --admin local/cloud-admin.test.json --page http://127.0.0.1:8483/
//
// Adresy, hasła i klucze w danych pokazowych są zmyślone; z pliku administratora nic nie jest wypisywane.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using NpgsqlTypes;
using SimpleSpamKiller.Cloud.Admin;
using SimpleSpamKiller.Core.Cloud;
using SimpleSpamKiller.Core.Rules;

var repository = FindRepository();
var portIndex = Array.IndexOf(args, "--port");
int? port = portIndex > 0 && portIndex + 1 < args.Length ? int.Parse(args[portIndex + 1], CultureInfo.InvariantCulture) : null;
if (args.FirstOrDefault() == "static")
{
    await Serve.RunAsync(null, Path.Combine(repository, "web"), port ?? 8483, noTotp: false);
    return 0;
}

var admin = CloudAdminSettings.Load(Path.Combine(repository, "local", "cloud-admin.test.json"));
var productionFile = Path.Combine(repository, "local", "cloud-admin.json");
if (File.Exists(productionFile) && CloudAdminSettings.Load(productionFile).ProjectRef == admin.ProjectRef)
    throw new InvalidOperationException("local/cloud-admin.test.json wskazuje prawdziwy projekt (to samo id co cloud-admin.json) – odmawiam.");
await using var data = admin.CreateDataSource("simplespamkiller-web-preview");
var keyFile = Path.Combine(repository, "local", "preview", "agent-key.pem");

switch (args.FirstOrDefault())
{
    case "seed":
        await Seed.RunAsync(data, keyFile);
        return 0;
    case "passwords":
        return await Seed.CheckPasswordsAsync(data, keyFile);
    case "reset":
        await Seed.ResetAsync(data);
        return 0;
    case "serve":
        await Serve.RunAsync(data, Path.Combine(repository, "web"), port ?? 8482, args.Contains("--no-totp"));
        return 0;
    default:
        Console.Error.WriteLine("Użycie: dotnet run tools/web-preview.cs -- seed | serve [--port 8482] [--no-totp] | passwords | reset | static [--port 8483]");
        return 2;
}

static string FindRepository()
{
    var start = AppContext.GetData("EntryPointFilePath") is string entry ? Path.GetDirectoryName(entry)! : Environment.CurrentDirectory;
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "SimpleSpamKiller.slnx"))) return directory.FullName;
    throw new InvalidOperationException("Nie znaleziono katalogu repozytorium (SimpleSpamKiller.slnx).");
}

static class Demo
{
    public static readonly Guid OwnerId = Guid.Parse("7c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f");
    public const string OwnerEmail = "wlasciciel@example.com";
    public const string Password = "podglad";
    public const string TotpCode = "123456";
}

// ======================================================================================================================
// Dane pokazowe
// ======================================================================================================================
static class Seed
{
    private const string DataReset = """
            delete from spamkiller.enrollment_codes where true;
            delete from spamkiller.agents where true;
            delete from spamkiller.accounts where true;
            delete from spamkiller.rule_instances where true;
            delete from spamkiller.rule_definitions where true;
            delete from spamkiller.catalog where true;
            update spamkiller.settings set gmail_address = null, gmail_password_enc = null, gmail_password_key = null,
                   report_recipients = '{}', look_back_days = 7, poll_minutes = 15 where id = 1;
            """;

    /// <summary>Dane SimpleSpamKillera precz, właściciel pokazowy (i jego konto w Auth) precz; inni właściciele zostają.</summary>
    public static async Task ResetAsync(NpgsqlDataSource data)
    {
        await ExecAsync(data, DataReset + "delete from auth.users where id = @u;", ("u", Demo.OwnerId));
        Console.WriteLine("Dane SimpleSpamKillera w próbnym projekcie wyczyszczone, właściciel pokazowy usunięty.");
    }

    public static async Task RunAsync(NpgsqlDataSource data, string keyFile)
    {
        await MigrationRunner.ApplyAsync(data, Migration.Embedded(), null, CancellationToken.None);
        await ExecAsync(data, DataReset + """
            insert into auth.users (instance_id, id, aud, role, email, created_at, updated_at)
            values ('00000000-0000-0000-0000-000000000000', @u, 'authenticated', 'authenticated', @e, now(), now())
            on conflict (id) do nothing;
            insert into spamkiller.owners (user_id, email) values (@u, @e) on conflict (user_id) do nothing;
            """, ("u", Demo.OwnerId), ("e", Demo.OwnerEmail));
        Console.WriteLine("Dane SimpleSpamKillera w próbnym projekcie wyczyszczone; właściciel pokazowy dodany.");

        // Agent: klucz na dysku (sprawdzenie haseł wpisanych na stronie), rejestracja i katalog jak przez Data API.
        using var key = AgentKeyPair.Generate();
        Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
        await File.WriteAllTextAsync(keyFile, key.ExportPrivateKeyPem());
        var code = await ScalarAsync(data, "select spamkiller.admin_enrollment_code('malinka', 1)");
        var enrolled = await AgentCallAsync(data, "agent_enroll", ("p_code", code), ("p_public_key", key.PublicKey));
        var token = enrolled["token"]!.GetValue<string>();
        var catalog = RuleCatalogExport.ToJson();
        await AgentCallAsync(data, "agent_catalog_put", ("p_token", token), ("p_hash", RuleCatalogExport.Hash(catalog)),
            ("p_definitions", catalog), ("p_agent_version", "0.0.1"));
        Console.WriteLine($"Agent „malinka”, klucz {key.Fingerprint} (prywatny: local/preview/agent-key.pem).");

        // Konfiguracja – tymi samymi funkcjami co strona (jako właściciel).
        var version = await VersionAsync(data);
        async Task<JsonNode> Owner(string function, params (string Name, object? Value)[] args)
        {
            var result = await OwnerCallAsync(data, function, [("p_version", version), .. args]);
            version = result["version"]!.GetValue<long>();
            return result;
        }
        JsonObject Password(string text) => new() { ["enc"] = AgentKeys.Encrypt(key.PublicKey, text), ["key"] = key.Fingerprint };

        await Owner("owner_account_save", ("p", new JsonObject
        {
            ["address"] = "anna@o2.example", ["login"] = "anna", ["idle"] = true, ["intervalMinutes"] = 2, ["password"] = Password("haslo-pokazowe-1"),
        }));
        await Owner("owner_account_save", ("p", new JsonObject
        {
            ["address"] = "piotr@o2.example", ["login"] = "piotr", ["idle"] = false, ["intervalMinutes"] = 5, ["password"] = Password("haslo-pokazowe-2"),
            ["note"] = "konto do newsletterów",
        }));
        await Owner("owner_account_save", ("p", new JsonObject
        {
            ["address"] = "stare@o2.example", ["login"] = "stare", ["enabled"] = false,
        }));
        await Owner("owner_rule_save", ("p", new JsonObject
        {
            ["definition"] = "sender-name-ends-with", ["name"] = "Reklamy o2", ["mode"] = "active",
            ["parameters"] = new JsonObject { ["address"] = "o2@o2.pl", ["text"] = " /o2" },
        }));
        await Owner("owner_rule_save", ("p", new JsonObject
        {
            ["definition"] = "sender-domain-in", ["name"] = "Czarna lista domen", ["mode"] = "active",
            ["parameters"] = new JsonObject { ["domains"] = new JsonArray("spam.example", "promocje.example", "@okazje.example>") },
        }));
        await Owner("owner_rule_save", ("p", new JsonObject
        {
            ["definition"] = "sender-and-body-contains-any", ["name"] = "OLX ze skracaczami", ["mode"] = "test",
            ["parameters"] = new JsonObject { ["sender"] = "olx", ["fragments"] = new JsonArray("bit.ly/", "tinyurl.com/") },
        }));
        await Owner("owner_rule_save", ("p", new JsonObject
        {
            ["definition"] = "mark-old-read", ["name"] = "Stare nieprzeczytane", ["mode"] = "active",
            ["parameters"] = new JsonObject { ["days"] = 7 },
        }));
        await Owner("owner_rule_save", ("p", new JsonObject
        {
            ["definition"] = "subject-contains", ["name"] = "Temat „wygrałeś”", ["mode"] = "off",
            ["parameters"] = new JsonObject { ["text"] = "wygrałeś" },
        }));
        await Owner("owner_settings_save", ("p", new JsonObject
        {
            ["reportTime"] = "23:55", ["reportTimeZone"] = "Europe/Warsaw", ["reportRecipients"] = new JsonArray("ja@example.com"),
            ["gmailAddress"] = "nadawca.pokazowy@example.com", ["gmailPassword"] = Password("abcdefghijklmnop"),
        }));
        Console.WriteLine($"Konfiguracja: 3 konta, 5 reguł, raport z nadawcą (wersja {version}).");

        // Stan agenta – jak po zgłoszeniu (zna wersję o jedną starszą: strona pokaże „zmiany dotrą ok. …”).
        var now = DateTimeOffset.UtcNow;
        string T(TimeSpan ago) => (now - ago).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var status = new JsonObject
        {
            ["version"] = "0.0.1", ["host"] = "malinka", ["startedAt"] = T(TimeSpan.FromDays(2.3)), ["keyFingerprint"] = key.Fingerprint,
            ["accounts"] = new JsonArray(
                new JsonObject
                {
                    ["address"] = "anna@o2.example", ["mode"] = "IDLE, pełne sprawdzenie co 2 min", ["lastCheck"] = T(TimeSpan.FromMinutes(1)),
                    ["lastSuccess"] = T(TimeSpan.FromMinutes(1)), ["lastError"] = null, ["failingSince"] = null, ["failures"] = 0,
                    ["movedToday"] = 7, ["testToday"] = 1, ["markedToday"] = 12, ["errorsToday"] = 0,
                },
                new JsonObject
                {
                    ["address"] = "piotr@o2.example", ["mode"] = "co 5 min", ["lastCheck"] = T(TimeSpan.FromMinutes(3)),
                    ["lastSuccess"] = T(TimeSpan.FromHours(5)), ["lastError"] = "Logowanie odrzucone: Authentication failed.",
                    ["failingSince"] = T(TimeSpan.FromHours(5)), ["failures"] = 6, ["movedToday"] = 0, ["testToday"] = 0, ["markedToday"] = 0,
                    ["errorsToday"] = 6,
                }),
            ["problems"] = new JsonArray(),
            ["report"] = new JsonObject { ["lastDay"] = now.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["lastSentAt"] = T(TimeSpan.FromHours(11)), ["problem"] = null },
        };
        await AgentCallAsync(data, "agent_poll", ("p_token", token), ("p_known_version", version - 1), ("p_catalog_hash", RuleCatalogExport.Hash(catalog)),
            ("p_agent_version", "0.0.1"), ("p_status", status));
        await ExecAsync(data, "update spamkiller.agents set config_version_seen = @v where revoked_at is null", ("v", version - 1));
        Console.WriteLine("Stan agenta zgłoszony. Podgląd: dotnet run tools/web-preview.cs -- serve");
    }

    /// <summary>Czy hasła zapisane w próbnym projekcie dają się odszyfrować kluczem pokazowego agenta (bez wypisywania haseł).</summary>
    public static async Task<int> CheckPasswordsAsync(NpgsqlDataSource data, string keyFile)
    {
        using var key = AgentKeyPair.FromPem(await File.ReadAllTextAsync(keyFile));
        var failures = 0;
        await using var command = data.CreateCommand("""
            select address, password_enc, password_key, password_set_at from spamkiller.accounts
            union all
            select 'Gmail ' || gmail_address, gmail_password_enc, gmail_password_key, gmail_password_set_at from spamkiller.settings
             where id = 1 and gmail_address is not null
            """);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var what = reader.GetString(0);
            if (reader.IsDBNull(1))
            {
                Console.WriteLine($"{what}: brak hasła");
                continue;
            }
            var plain = reader.GetString(2) == key.Fingerprint ? key.TryDecrypt(reader.GetString(1)) : null;
            var setAt = reader.GetFieldValue<DateTimeOffset>(3).ToLocalTime();
            Console.WriteLine($"{what}: {(plain is null ? "NIE DA SIĘ ODSZYFROWAĆ" : $"odszyfrowane, {Encoding.UTF8.GetByteCount(plain)} bajtów")} (ustawione {setAt:HH:mm:ss})");
            if (plain is null) failures++;
        }
        return failures == 0 ? 0 : 1;
    }

    private static async Task<long> VersionAsync(NpgsqlDataSource data) =>
        (long)(await ScalarObjectAsync(data, "select config_version from spamkiller.settings where id = 1"))!;

    private static async Task<string> ScalarAsync(NpgsqlDataSource data, string sql) => (string)(await ScalarObjectAsync(data, sql))!;

    private static async Task<object?> ScalarObjectAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecAsync(NpgsqlDataSource data, string sql, params (string Name, object Value)[] args)
    {
        await using var command = data.CreateCommand(sql);
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Funkcja agenta jako rola anon (jak przez Data API).</summary>
    private static Task<JsonNode> AgentCallAsync(NpgsqlDataSource data, string function, params (string Name, object? Value)[] args) =>
        CallAsync(data, function, "set local role anon", args);

    /// <summary>Funkcja strony jako właściciel pokazowy z TOTP.</summary>
    private static Task<JsonNode> OwnerCallAsync(NpgsqlDataSource data, string function, params (string Name, object? Value)[] args) =>
        CallAsync(data, function, "set local role authenticated", args, new JsonObject
        {
            ["sub"] = Demo.OwnerId.ToString(), ["role"] = "authenticated", ["aal"] = "aal2", ["email"] = Demo.OwnerEmail,
        });

    private static async Task<JsonNode> CallAsync(NpgsqlDataSource data, string function, string role, (string Name, object? Value)[] args,
        JsonObject? claims = null)
    {
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var setup = new NpgsqlCommand($"select set_config('request.jwt.claims', @c, true); {role};", connection, transaction))
        {
            setup.Parameters.AddWithValue("c", (claims ?? []).ToJsonString());
            await setup.ExecuteNonQueryAsync();
        }
        await using var command = new NpgsqlCommand(
            $"select to_jsonb(public.{function}({string.Join(", ", args.Select(a => $"{a.Name} => @{a.Name}"))}))::text", connection, transaction);
        foreach (var (name, value) in args)
            command.Parameters.Add(value switch
            {
                JsonNode node => new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = node.ToJsonString() },
                _ => new NpgsqlParameter(name, value ?? DBNull.Value)
            });
        var text = await command.ExecuteScalarAsync() as string;
        await transaction.CommitAsync();
        return JsonNode.Parse(text ?? "null") ?? JsonValue.Create(false);
    }
}

// ======================================================================================================================
// Serwer podglądu: pliki strony, udawane Auth, funkcje SQL
// ======================================================================================================================
static class Serve
{
    private sealed class Factor(string id, bool verified)
    {
        public string Id { get; } = id;
        public bool Verified { get; set; } = verified;
    }

    /// <param name="data">null – same pliki strony (prawdziwe Supabase Auth i funkcje SQL projektu z odnośnika).</param>
    public static async Task RunAsync(NpgsqlDataSource? data, string web, int port, bool noTotp)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        if (data is not null) MapFakeSupabase(app, data, noTotp);

        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".webmanifest"] = "application/manifest+json";
        var files = new PhysicalFileProvider(web);
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            await next();
        });
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types });

        if (data is null)
        {
            Console.WriteLine($"Strona: http://127.0.0.1:{port}/ – odnośnik: simplespamkiller cloud web-link --admin PLIK --page http://127.0.0.1:{port}/");
        }
        else
        {
            Console.WriteLine($"Podgląd ({Demo.OwnerEmail}, hasło {Demo.Password}, kod {Demo.TotpCode}):");
            Console.WriteLine($"http://127.0.0.1:{port}/#url=http%3A%2F%2F127.0.0.1%3A{port}&key=sb_publishable_podglad");
        }
        await app.RunAsync();
    }

    private static void MapFakeSupabase(WebApplication app, NpgsqlDataSource data, bool noTotp)
    {
        var gate = new Lock();
        var factors = new List<Factor>();
        if (!noTotp) factors.Add(new(Guid.NewGuid().ToString(), verified: true));
        var refreshTokens = new Dictionary<string, string>(StringComparer.Ordinal); // token odświeżania → aal sesji

        IResult Session(string aal)
        {
            var expiresAt = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            static string Base64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var claims = new JsonObject
            {
                ["sub"] = Demo.OwnerId.ToString(), ["email"] = Demo.OwnerEmail, ["role"] = "authenticated", ["aal"] = aal,
                ["exp"] = expiresAt, ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["session_id"] = "podglad"
            };
            var access = Base64Url("""{"alg":"none","typ":"JWT"}""") + "." + Base64Url(claims.ToJsonString()) + ".podglad";
            var refresh = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
            lock (gate) refreshTokens[refresh] = aal;
            return Results.Json(new JsonObject
            {
                ["access_token"] = access, ["token_type"] = "bearer", ["expires_in"] = 3600, ["expires_at"] = expiresAt, ["refresh_token"] = refresh,
                ["user"] = new JsonObject { ["id"] = Demo.OwnerId.ToString(), ["email"] = Demo.OwnerEmail }
            });
        }

        // Żądania tokenu podglądu (bez podpisu – to tylko ta atrapa); null – brak albo wygasły.
        static JsonObject? Claims(HttpContext context)
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
            try
            {
                var part = header[7..].Split('.')[1].Replace('-', '+').Replace('_', '/');
                part += new string('=', (4 - part.Length % 4) % 4);
                var claims = JsonNode.Parse(Convert.FromBase64String(part))!.AsObject();
                return claims["exp"]!.GetValue<long>() < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? null : claims;
            }
            catch (FormatException)
            {
                return null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        static async Task<JsonObject> BodyAsync(HttpContext context)
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var text = await reader.ReadToEndAsync();
            return string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject ?? [];
        }

        static IResult AuthError(int status, string code, string message) =>
            Results.Json(new JsonObject { ["code"] = status, ["error_code"] = code, ["msg"] = message }, statusCode: status);

        app.MapPost("/auth/v1/token", async (HttpContext context) =>
        {
            var body = await BodyAsync(context);
            var grant = context.Request.Query["grant_type"].ToString();
            Console.WriteLine($"auth token {grant}");
            if (grant == "password")
            {
                return body["email"]?.GetValue<string>() == Demo.OwnerEmail && body["password"]?.GetValue<string>() == Demo.Password
                    ? Session("aal1")
                    : AuthError(400, "invalid_credentials", "Invalid login credentials");
            }
            string? aal;
            lock (gate)
            {
                if (!refreshTokens.Remove(body["refresh_token"]?.GetValue<string>() ?? "", out aal)) aal = null;
            }
            return aal is null ? AuthError(400, "refresh_token_not_found", "Invalid Refresh Token: Refresh Token Not Found") : Session(aal);
        });
        app.MapGet("/auth/v1/user", (HttpContext context) =>
        {
            if (Claims(context) is null) return AuthError(401, "bad_jwt", "invalid JWT");
            lock (gate)
            {
                return Results.Json(new JsonObject
                {
                    ["id"] = Demo.OwnerId.ToString(), ["email"] = Demo.OwnerEmail,
                    ["factors"] = new JsonArray([.. factors.Select(f => (JsonNode)new JsonObject
                    {
                        ["id"] = f.Id, ["factor_type"] = "totp", ["friendly_name"] = "SimpleSpamKiller", ["status"] = f.Verified ? "verified" : "unverified"
                    })])
                });
            }
        });
        app.MapPost("/auth/v1/factors", () =>
        {
            var factor = new Factor(Guid.NewGuid().ToString(), verified: false);
            lock (gate) factors.Add(factor);
            return Results.Json(new JsonObject
            {
                ["id"] = factor.Id, ["type"] = "totp",
                ["totp"] = new JsonObject
                {
                    ["secret"] = "JBSWY3DPEHPK3PXP",
                    ["uri"] = "otpauth://totp/SimpleSpamKiller:wlasciciel%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=SimpleSpamKiller"
                }
            });
        });
        app.MapDelete("/auth/v1/factors/{id}", (string id) =>
        {
            lock (gate) factors.RemoveAll(f => f.Id == id && !f.Verified);
            return Results.Json(new JsonObject { ["id"] = id });
        });
        app.MapPost("/auth/v1/factors/{id}/challenge", () => Results.Json(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["type"] = "totp", ["expires_at"] = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()
        }));
        app.MapPost("/auth/v1/factors/{id}/verify", async (HttpContext context, string id) =>
        {
            var body = await BodyAsync(context);
            if (body["code"]?.GetValue<string>() != Demo.TotpCode) return AuthError(422, "mfa_verification_failed", "Invalid TOTP code entered");
            lock (gate)
            {
                foreach (var factor in factors.Where(f => f.Id == id)) factor.Verified = true;
            }
            return Session("aal2");
        });
        app.MapPost("/auth/v1/logout", () => Results.NoContent());

        app.MapPost("/rest/v1/rpc/{name}", async (HttpContext context, string name) =>
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            if (Claims(context) is not { } claims)
            {
                Console.WriteLine($"rpc {name}: 401 (brak albo wygasły token)");
                return Results.Json(new JsonObject { ["code"] = "PGRST301", ["message"] = "JWT expired" }, statusCode: 401);
            }
            var body = await BodyAsync(context);
            var (status, result) = await Rpc.CallAsync(data, name, body, claims);
            Console.WriteLine($"rpc {name}({string.Join(", ", body.Select(p => p.Key))}): {status}, {stopwatch.ElapsedMilliseconds} ms" +
                              (status >= 300 ? " " + result : ""));
            return status == 204 ? Results.NoContent() : Results.Content(result ?? "null", "application/json", Encoding.UTF8, status);
        });
    }
}

/// <summary>Wywołanie funkcji public.* tak jak PostgREST: dopasowanie po nazwach argumentów (z domyślnymi), rola
/// authenticated z żądaniami tokenu, transakcja tylko do odczytu dla STABLE/IMMUTABLE, kody HTTP błędów według PostgREST.</summary>
static partial class Rpc
{
    private sealed record Candidate(string[] Names, string[] Types, string[] Categories, int Defaults, char Volatility, string Returns, bool ReturnsSet);

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();

    public static async Task<(int Status, string? Body)> CallAsync(NpgsqlDataSource data, string name, JsonObject body, JsonObject claims)
    {
        if (!Identifier().IsMatch(name)) return (404, Error("PGRST202", $"Could not find the function public.{name} in the schema cache"));
        await using var connection = await data.OpenConnectionAsync();
        var candidates = new List<Candidate>();
        await using (var lookup = new NpgsqlCommand("""
            select coalesce(p.proargnames[1:p.pronargs], '{}'),
                   array(select format_type(t, null) from unnest(p.proargtypes::oid[]) with ordinality u(t, i) order by u.i),
                   array(select ty.typcategory::text from unnest(p.proargtypes::oid[]) with ordinality u(t, i)
                          join pg_type ty on ty.oid = u.t order by u.i),
                   p.pronargdefaults, p.provolatile, format_type(p.prorettype, null), p.proretset
              from pg_proc p where p.pronamespace = 'public'::regnamespace and p.proname = @n
            """, connection))
        {
            lookup.Parameters.AddWithValue("n", name);
            await using var reader = await lookup.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                candidates.Add(new(reader.GetFieldValue<string[]>(0), reader.GetFieldValue<string[]>(1), reader.GetFieldValue<string[]>(2),
                    reader.GetInt16(3), reader.GetChar(4), reader.GetString(5), reader.GetBoolean(6)));
        }
        var keys = body.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var matching = candidates.Where(c => keys.All(c.Names.Contains) && c.Names.Take(c.Names.Length - c.Defaults).All(keys.Contains)).ToList();
        if (matching.Count == 0)
            return (404, Error("PGRST202", $"Could not find the function public.{name}({string.Join(", ", keys.Order(StringComparer.Ordinal))}) in the schema cache"));
        if (matching.Count > 1) return (300, Error("PGRST203", $"Could not choose the best candidate function between: public.{name}"));
        var function = matching[0];

        var arguments = new List<string>();
        for (var i = 0; i < function.Names.Length; i++)
        {
            var argument = function.Names[i];
            if (!keys.Contains(argument) || !Identifier().IsMatch(argument)) continue;
            var node = $"(@body::jsonb -> '{argument}')";
            var expression = function.Types[i] switch
            {
                "jsonb" => node,
                "json" => $"{node}::json",
                _ when function.Categories[i] == "A" =>
                    $"(case when jsonb_typeof({node}) = 'array' then array(select jsonb_array_elements_text({node})) end)::{function.Types[i]}",
                _ => $"(@body::jsonb ->> '{argument}')::{function.Types[i]}"
            };
            arguments.Add($"{argument} => {expression}");
        }
        var call = $"public.{name}({string.Join(", ", arguments)})";
        var sql = function.ReturnsSet ? $"select coalesce(jsonb_agg(to_jsonb(r)), '[]'::jsonb)::text from {call} r"
            : function.Returns == "void" ? $"select {call}::text" : $"select to_jsonb({call})::text";

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            if (function.Volatility is 's' or 'i')
            {
                await using var readOnly = new NpgsqlCommand("set transaction read only", connection, transaction);
                await readOnly.ExecuteNonQueryAsync();
            }
            await using (var jwt = new NpgsqlCommand("select set_config('request.jwt.claims', @c, true)", connection, transaction))
            {
                jwt.Parameters.AddWithValue("c", claims.ToJsonString());
                await jwt.ExecuteNonQueryAsync();
            }
            await using (var role = new NpgsqlCommand("set local role authenticated", connection, transaction)) await role.ExecuteNonQueryAsync();
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Jsonb) { Value = body.ToJsonString() });
            var result = await command.ExecuteScalarAsync();
            await transaction.CommitAsync();
            return function.Returns == "void" ? (204, null) : (200, result as string ?? "null");
        }
        catch (PostgresException e)
        {
            return (HttpStatus(e.SqlState), new JsonObject
            {
                ["code"] = e.SqlState, ["details"] = e.Detail, ["hint"] = e.Hint, ["message"] = e.MessageText
            }.ToJsonString());
        }
    }

    /// <summary>Tabela PostgREST „HTTP status codes” dla błędów Postgresa (rola authenticated: 42501 → 403; PTxyz – status xyz).</summary>
    private static int HttpStatus(string state) => state switch
    {
        "42501" => 403,
        _ when state.StartsWith("PT", StringComparison.Ordinal)
               && int.TryParse(state.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var status) => status,
        "P0001" => 400,
        "23503" or "23505" => 409,
        "42883" or "42P01" => 404,
        "25006" => 405,
        _ when state[..2] is "08" or "53" => 503,
        _ when state[..2] is "28" or "0L" or "0P" => 403,
        _ when state[..2] is "09" or "25" or "2D" or "38" or "39" or "3B" or "40" or "54" or "55" or "57" or "58" or "F0" or "HV" or "P0" or "XX" => 500,
        _ => 400
    };

    private static string Error(string code, string message) => new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString();
}
