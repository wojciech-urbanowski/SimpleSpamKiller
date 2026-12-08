using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SimpleSpamKiller.Core;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Reports;
using SimpleSpamKiller.Core.Rules;
using SimpleSpamKiller.Data;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// <c>mail-preview --out PLIK.html (--sample | --config PLIK [--data KATALOG] [--hours N])</c> – raport do pliku, bez
/// wysyłania: z danych pokazowych albo z dziennika agenta z ostatnich N godzin.
/// </summary>
internal static class MailPreviewCommand
{
    public const string Usage =
        "  mail-preview --out PLIK.html (--sample | --config PLIK [--data KATALOG] [--hours N])\n" +
        "              raport dzienny do pliku, bez wysyłania: z danych pokazowych albo z dziennika agenta (domyślnie 24 h)";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? output = null;
        string? configPath = null;
        string? dataDirectory = null;
        var hours = 24;
        var sample = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--data" when i + 1 < args.Length:
                    dataDirectory = args[++i];
                    break;
                case "--hours" when i + 1 < args.Length && int.TryParse(args[i + 1], out var h) && h is > 0 and <= 24 * 90:
                    hours = h;
                    i++;
                    break;
                case "--sample":
                    sample = true;
                    break;
                default:
                    Console.Error.WriteLine($"Nieznana albo niepełna opcja: {args[i]}\n{Usage}");
                    return 2;
            }
        }

        if (output is null || (!sample && configPath is null))
        {
            Console.Error.WriteLine($"Brak --out albo źródła danych.\n{Usage}");
            return 2;
        }

        ReportMessage message;
        var now = TimeProvider.System.GetUtcNow();
        if (sample)
        {
            message = DailyReportBuilder.Build(ReportSamples.Create(now, TimeZoneInfo.FindSystemTimeZoneById(ReportConfig.DefaultTimeZoneId)));
        }
        else
        {
            AgentConfig config;
            try
            {
                config = LocalConfigLoader.Load(configPath!);
            }
            catch (ConfigException e)
            {
                Console.Error.WriteLine(e.Message);
                return 2;
            }

            dataDirectory = Path.GetFullPath(dataDirectory ?? Path.GetDirectoryName(Path.GetFullPath(configPath!))!);
            var store = await SqliteAgentStore.OpenAsync(Path.Combine(dataDirectory, SqliteAgentStore.DefaultFileName), cancellationToken);
            var status = new AgentStatus(now);
            var agent = new AgentInfo(AppInfo.Version, Environment.MachineName, now, DryRun: false);
            var service = new ReportService(store, null, status, agent, TimeProvider.System, NullLogger.Instance);
            var timeZone = config.Report?.TimeZone ?? TimeZoneInfo.FindSystemTimeZoneById(ReportConfig.DefaultTimeZoneId);
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);
            message = await service.BuildAsync(config, RuleSet.Compile(config.Rules), day, now.AddHours(-hours), now, cancellationToken);
        }

        await File.WriteAllTextAsync(output, message.Html, new UTF8Encoding(false), cancellationToken);
        Console.WriteLine($"Temat: {message.Subject}");
        Console.WriteLine($"Zapisano: {Path.GetFullPath(output)}");
        return 0;
    }
}
