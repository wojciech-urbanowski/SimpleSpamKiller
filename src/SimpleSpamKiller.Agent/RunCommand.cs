using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Cloud;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Cloud;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Data;
using SimpleSpamKiller.Mail;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// <c>run --config PLIK [--data KATALOG] [--dry-run] [--minutes N] [--verbose]</c> – praca ciągła: pętle kont, raport
/// dzienny, dziennik. Zatrzymanie: Ctrl+C albo SIGTERM (systemd) – kończy bieżące polecenia IMAP i zamyka połączenia.
/// </summary>
internal static class RunCommand
{
    public const int AlreadyRunningExitCode = 4;

    public const string Usage =
        "  run --config PLIK [--data KATALOG] [--dry-run] [--minutes N] [--verbose]\n" +
        "              praca ciągła: pilnowanie kont, raport dzienny; PLIK to plik agenta z sekcją cloud (konfiguracja\n" +
        "              z chmury, po enroll) albo lokalny plik z kontami i regułami (wczytywany na nowo po zmianie);\n" +
        "              --data – baza i dziennik (domyślnie katalog pliku konfiguracji); --dry-run – nic nie jest przenoszone;\n" +
        "              --minutes – zakończ po N minutach (do prób)";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? configPath = null;
        string? dataDirectory = null;
        int? minutes = null;
        var dryRun = false;
        var verbose = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--data" when i + 1 < args.Length:
                    dataDirectory = args[++i];
                    break;
                case "--minutes" when i + 1 < args.Length && int.TryParse(args[i + 1], out var m) && m > 0:
                    minutes = m;
                    i++;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                default:
                    Console.Error.WriteLine($"Nieznana albo niepełna opcja: {args[i]}\n{Usage}");
                    return 2;
            }
        }

        if (configPath is null)
        {
            Console.Error.WriteLine($"Brak --config.\n{Usage}");
            return 2;
        }

        configPath = Path.GetFullPath(configPath);
        if (!File.Exists(configPath))
        {
            Console.Error.WriteLine($"Nie ma pliku konfiguracji: {configPath}");
            return 2;
        }

        dataDirectory = Path.GetFullPath(dataDirectory ?? Path.GetDirectoryName(configPath)!);
        using var instance = InstanceLock.TryAcquire(dataDirectory);
        if (instance is null)
        {
            Console.Error.WriteLine($"Agent z katalogiem danych {dataDirectory} już działa.");
            return AlreadyRunningExitCode;
        }

        using var logger = new DailyFileLogger(Path.Combine(dataDirectory, "logs"), verbose ? LogLevel.Debug : LogLevel.Information, TimeProvider.System);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (minutes is not null)
            limit.CancelAfter(TimeSpan.FromMinutes(minutes.Value));

        var store = await SqliteAgentStore.OpenAsync(Path.Combine(dataDirectory, SqliteAgentStore.DefaultFileName), limit.Token);
        var status = new AgentStatus(TimeProvider.System.GetUtcNow());
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        IConfigSource source;
        AgentKeyPair? key = null;
        try
        {
            if (AgentCloudSettings.HasCloudSection(configPath))
            {
                // Plik agenta z sekcją cloud: konfiguracja z chmury (etap 3); token i klucz z rejestracji (enroll).
                var cloud = AgentCloudSettings.Load(configPath);
                var token = AgentFiles.ReadToken(cloud.TokenPath);
                key = AgentFiles.ReadKey(cloud.KeyPath);
                if (token is null || key is null)
                {
                    Console.Error.WriteLine($"Agent nie jest zarejestrowany (brak {cloud.TokenPath} albo {cloud.KeyPath}) – najpierw enroll.");
                    return 2;
                }

                source = new CloudConfigSource(
                    new SupabaseAgentApi(http, cloud.Url, cloud.PublishableKey, token),
                    key,
                    new FileCloudConfigCache(cloud.CachePath),
                    status,
                    store,
                    TimeProvider.System,
                    logger);
            }
            else
            {
                source = new LocalFileConfigSource(configPath, logger);
            }
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        using (key)
        {
            var host = new AgentHost(source, new ImapMailboxConnector(), store, new GmailReportSender(), TimeProvider.System, logger, dryRun, status);
            await host.RunAsync(limit.Token);
        }

        return 0;
    }
}
