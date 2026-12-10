using Npgsql;
using SimpleSpamKiller.Cloud.Admin;
using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// <c>cloud migrate|status|owner|agent-code|import --admin PLIK …</c> – narzędzia właściciela (połączenie z bazą hasłem
/// bazy, tylko na komputerze właściciela). Polecenia zmieniające chmurę bez <c>--confirm</c> tylko pokazują plan.
/// </summary>
internal static class CloudCommand
{
    public const string Usage =
        "  cloud migrate --admin PLIK [--confirm]                 schemat bazy (brakujące migracje)\n" +
        "  cloud status --admin PLIK                              stan chmury: migracje, wersja konfiguracji, agent\n" +
        "  cloud owner --admin PLIK --email ADRES [--confirm]     właściciel strony (konto Supabase Auth z TOTP)\n" +
        "  cloud agent-code --admin PLIK --name NAZWA [--hours H] [--confirm]\n" +
        "                                                         jednorazowy kod rejestracji agenta (enroll)\n" +
        "  cloud import --admin PLIK --config LOKALNY [--confirm] konta, reguły i ustawienia z lokalnego pliku do chmury\n" +
        "              (zastępuje konfigurację w chmurze; hasła szyfrowane kluczem zarejestrowanego agenta)\n" +
        "  cloud import --admin PLIK --config LOKALNY --rules-only [--confirm]\n" +
        "              same reguły: nowe jako próbne, istniejące – nazwa i parametry z pliku, tryb bez zmian; konta zostają\n" +
        "  cloud web-link --admin PLIK [--page ADRES]             odnośnik do panelu WWW z adresem projektu (bez sekretów)";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var action = args[0];
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var confirm = false;
        var rulesOnly = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--confirm")
                confirm = true;
            else if (args[i] == "--rules-only")
                rulesOnly = true;
            else if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
                options[args[i][2..]] = args[++i];
            else
            {
                Console.Error.WriteLine($"Nieznana albo niepełna opcja: {args[i]}\n{Usage}");
                return 2;
            }
        }

        if (!options.TryGetValue("admin", out var adminPath) || !File.Exists(adminPath))
        {
            Console.Error.WriteLine($"Brak pliku administratora (--admin).\n{Usage}");
            return 2;
        }

        CloudAdminSettings admin;
        try
        {
            admin = CloudAdminSettings.Load(adminPath);
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        Console.WriteLine($"Chmura: {admin}");
        if (action == "web-link")
            return WebLink(admin, options);

        await using var dataSource = admin.CreateDataSource();
        try
        {
            return action switch
            {
                "migrate" => await MigrateAsync(dataSource, confirm, cancellationToken),
                "status" => await StatusAsync(dataSource, cancellationToken),
                "owner" => await OwnerAsync(dataSource, options, confirm, cancellationToken),
                "agent-code" => await AgentCodeAsync(dataSource, options, confirm, cancellationToken),
                "import" when rulesOnly => await ImportRulesAsync(dataSource, options, confirm, cancellationToken),
                "import" => await ImportAsync(dataSource, options, confirm, cancellationToken),
                _ => Unknown(action),
            };
        }
        catch (PostgresException e)
        {
            Console.Error.WriteLine($"Błąd bazy: {e.MessageText}");
            return 1;
        }
        catch (NpgsqlException e)
        {
            Console.Error.WriteLine($"Brak połączenia z bazą: {e.Message}");
            return 1;
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int WebLink(CloudAdminSettings admin, Dictionary<string, string> options)
    {
        if (admin.PublishableKey is not { } key)
        {
            Console.Error.WriteLine("W pliku administratora brak publishableKey (klucz publikowalny: Project Settings → API Keys).");
            return 2;
        }

        OwnerWebLink link;
        try
        {
            link = OwnerWebLink.Create(options.GetValueOrDefault("page", OwnerWebLink.DefaultPage), admin.Url.ToString(), key);
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        Console.WriteLine("Odnośnik do panelu (otwórz go raz w każdej przeglądarce – zapamięta projekt; nie zawiera sekretów):");
        Console.WriteLine(link.ToUri());
        Console.WriteLine("Logowanie: konto z panelu Supabase (Authentication → Users → Add user); TOTP dodaje strona przy pierwszym " +
                          "logowaniu, a właścicielem czyni konto dopiero: cloud owner --email ADRES --confirm.");
        return 0;
    }

    private static async Task<int> MigrateAsync(NpgsqlDataSource dataSource, bool confirm, CancellationToken cancellationToken)
    {
        var migrations = Migration.Embedded();
        var status = await MigrationRunner.StatusAsync(dataSource, migrations, cancellationToken);
        PrintMigrations(status);
        if (status.Changed.Count > 0 || status.Unknown.Count > 0)
            return 1;
        if (status.Pending.Count == 0)
            return 0;
        if (!confirm)
        {
            Console.WriteLine("Plan – bez zmian. Zastosowanie: dodaj --confirm.");
            return 0;
        }

        var done = await MigrationRunner.ApplyAsync(dataSource, migrations, Console.WriteLine, cancellationToken);
        Console.WriteLine($"Zastosowano migracje: {done.Count}.");
        return 0;
    }

    private static async Task<int> StatusAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        var migrations = await MigrationRunner.StatusAsync(dataSource, Migration.Embedded(), cancellationToken);
        PrintMigrations(migrations);
        if (migrations.Applied.Count == 0)
            return 0;

        var state = await CloudAdmin.StateAsync(dataSource, cancellationToken);
        Console.WriteLine($"Konfiguracja: wersja {state.ConfigVersion}, konta {state.Accounts}, reguły {state.Rules}, " +
            $"sprawdzanie przez agenta co {state.PollMinutes} min, katalog definicji: {state.CatalogHash ?? "brak"}.");
        if (state.Agent is not { } agent)
        {
            Console.WriteLine("Agent: brak (cloud agent-code, potem enroll na Raspberry Pi).");
            return 0;
        }

        var seen = agent.LastSeenAt is { } at ? $"{at.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "jeszcze nie";
        Console.WriteLine($"Agent: {agent.Name}, klucz {agent.KeyFingerprint}, wersja {agent.Version ?? "?"}, ostatni kontakt: {seen}, " +
            $"zna konfigurację w wersji {agent.ConfigVersionSeen?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}.");
        if (agent.StatusJson is { } statusJson)
            Console.WriteLine($"Stan agenta: {statusJson}");
        return 0;
    }

    private static async Task<int> OwnerAsync(NpgsqlDataSource dataSource, Dictionary<string, string> options, bool confirm,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("email", out var email))
        {
            Console.Error.WriteLine("Brak --email.");
            return 2;
        }

        if (!confirm)
        {
            Console.WriteLine($"Plan: właścicielem strony zostanie konto {email} (musi być w Supabase Auth i mieć TOTP). Dodaj --confirm.");
            return 0;
        }

        Console.WriteLine($"Właściciel dodany: {await CloudAdmin.AddOwnerAsync(dataSource, email, cancellationToken)}.");
        return 0;
    }

    private static async Task<int> AgentCodeAsync(NpgsqlDataSource dataSource, Dictionary<string, string> options, bool confirm,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("name", out var name))
        {
            Console.Error.WriteLine("Brak --name (np. rasp3).");
            return 2;
        }

        var hours = options.TryGetValue("hours", out var hoursText) && int.TryParse(hoursText, out var h) ? h : 24;
        if (!confirm)
        {
            Console.WriteLine($"Plan: kod rejestracji agenta „{name}” ważny {hours} h; rejestracja odwoła obecnego agenta. Dodaj --confirm.");
            return 0;
        }

        var code = await CloudAdmin.CreateEnrollmentCodeAsync(dataSource, name, hours, cancellationToken);
        Console.WriteLine($"Kod rejestracji (jednorazowy, ważny {hours} h): {code}");
        Console.WriteLine("Na agencie: simplespamkiller enroll --config <plik agenta> (zapyta o kod).");
        return 0;
    }

    private static async Task<int> ImportAsync(NpgsqlDataSource dataSource, Dictionary<string, string> options, bool confirm,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("config", out var configPath))
        {
            Console.Error.WriteLine("Brak --config (lokalny plik z kontami i regułami, wzór: examples/dev-config.json).");
            return 2;
        }

        AgentConfig config;
        try
        {
            config = LocalConfigLoader.Load(configPath);
        }
        catch (ConfigException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        var errors = CloudAdmin.Validate(config);
        foreach (var error in errors)
            Console.Error.WriteLine(error);
        if (errors.Count > 0)
            return 2;

        var agent = await CloudAdmin.ActiveAgentAsync(dataSource, cancellationToken);
        Console.WriteLine($"Konta: {string.Join(", ", config.Accounts.Select(a => a.Address))}");
        Console.WriteLine($"Reguły: {config.Rules.Count}; okno wsteczne {config.LookBackDays} dni; raport: " +
            (config.Report is null ? "wyłączony" : $"o {config.Report.Time:HH\\:mm} do {string.Join(", ", config.Report.Recipients)}") +
            $"; nadawca: {config.Gmail?.Address ?? "brak"}.");
        Console.WriteLine(agent is null
            ? "Agent: brak – najpierw cloud agent-code i enroll (hasła szyfruje się jego kluczem)."
            : $"Hasła zostaną zaszyfrowane kluczem agenta „{agent.Name}” ({agent.KeyFingerprint}).");
        if (agent is null)
            return 1;
        if (!confirm)
        {
            Console.WriteLine("Plan – bez zmian. Import ZASTĄPI konta, reguły i ustawienia w chmurze; dodaj --confirm.");
            return 0;
        }

        var result = await CloudAdmin.ImportAsync(dataSource, config, cancellationToken);
        Console.WriteLine($"Zaimportowano: konta {result.Accounts}, reguły {result.Rules}, nadawca {(result.Gmail ? "tak" : "nie")}; " +
            $"wersja konfiguracji {result.ConfigVersion}. Agent pobierze ją przy najbliższym sprawdzeniu.");
        return 0;
    }

    /// <summary>Import samych reguł (np. starego programu): nowe jako próbne, istniejące bez zmiany trybu; konta zostają.</summary>
    private static async Task<int> ImportRulesAsync(NpgsqlDataSource dataSource, Dictionary<string, string> options, bool confirm,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("config", out var configPath))
        {
            Console.Error.WriteLine("Brak --config (lokalny plik z sekcją „rules”, wzór: examples/dev-config.json).");
            return 2;
        }

        AgentConfig config;
        try
        {
            config = LocalConfigLoader.Load(configPath);
        }
        catch (ConfigException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        var errors = CloudAdmin.ValidateRules(config.Rules);
        foreach (var error in errors)
            Console.Error.WriteLine(error);
        if (errors.Count > 0)
            return 2;

        var existing = await CloudAdmin.RuleIdsAsync(dataSource, cancellationToken);
        foreach (var rule in config.Rules)
        {
            Console.WriteLine(existing.Contains(rule.Id)
                ? $"  {rule.Id} „{rule.Name}” – już jest: nazwa i parametry z pliku, tryb bez zmian"
                : $"  {rule.Id} „{rule.Name}” – nowa, w trybie próbnym");
        }

        if (config.Accounts.Count > 0)
            Console.WriteLine($"Konta z pliku ({config.Accounts.Count}) i ustawienia są pomijane – import samych reguł.");
        if (!confirm)
        {
            Console.WriteLine("Plan – bez zmian. Zastosowanie: dodaj --confirm.");
            return 0;
        }

        var result = await CloudAdmin.ImportRulesAsync(dataSource, config.Rules, cancellationToken);
        Console.WriteLine($"Reguły: nowe {result.Added} (próbne), zaktualizowane {result.Updated}; wersja konfiguracji {result.ConfigVersion}. " +
            "Tryb przełączysz w panelu (Reguły).");
        return 0;
    }

    private static void PrintMigrations(MigrationStatus status)
    {
        Console.WriteLine($"Migracje: zastosowane {status.Applied.Count}, do zastosowania {status.Pending.Count}" +
            (status.Pending.Count > 0 ? $" ({string.Join(", ", status.Pending.Select(m => $"{m.Version}_{m.Name}"))})" : "") + ".");
        foreach (var changed in status.Changed)
            Console.Error.WriteLine($"Migracja {changed} różni się od zastosowanej w bazie – zmiany schematu idą nową migracją.");
        foreach (var unknown in status.Unknown)
            Console.Error.WriteLine($"Baza ma migrację {unknown}, której ten program nie zna – nowsza wersja programu?");
    }

    private static int Unknown(string action)
    {
        Console.Error.WriteLine($"Nieznane polecenie cloud {action}.\n{Usage}");
        return 2;
    }
}
