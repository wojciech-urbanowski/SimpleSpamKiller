using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Core.Agent;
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
        "              praca ciągła: pilnowanie kont, raport dzienny; plik konfiguracji jest wczytywany na nowo po zmianie;\n" +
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
        var host = new AgentHost(
            new LocalFileConfigSource(configPath, logger),
            new ImapMailboxConnector(),
            store,
            new GmailReportSender(),
            TimeProvider.System,
            logger,
            dryRun);
        await host.RunAsync(limit.Token);
        return 0;
    }
}
