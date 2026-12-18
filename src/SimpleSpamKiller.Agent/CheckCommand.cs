using MailKit.Security;
using SimpleSpamKiller.Core.Checking;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Rules;
using SimpleSpamKiller.Mail;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// <c>check --config PLIK [--dry-run] [--days N] [--account ADRES]</c> – jedno sprawdzenie skrzynek z lokalnego pliku
/// konfiguracji (etap 1; docelowo konfiguracja z chmury i praca ciągła – <c>run</c>).
/// </summary>
internal static class CheckCommand
{
    public const string Usage =
        "  check --config PLIK [--dry-run] [--days N] [--account ADRES]\n" +
        "              jedno sprawdzenie skrzynek z pliku konfiguracji (wzór: examples/dev-config.json);\n" +
        "              --dry-run – tylko odczyt: pokazuje, co zostałoby przeniesione i oznaczone;\n" +
        "              --days – okno przeglądu (domyślnie lookBackDays z pliku)";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? configPath = null;
        string? accountFilter = null;
        int? days = null;
        var dryRun = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--account" when i + 1 < args.Length:
                    accountFilter = args[++i];
                    break;
                case "--days" when i + 1 < args.Length && int.TryParse(args[i + 1], out var d) && d is >= 1 and <= 365:
                    days = d;
                    i++;
                    break;
                case "--dry-run":
                    dryRun = true;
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

        var rules = RuleSet.Compile(config.Rules);
        foreach (var problem in rules.Problems)
            Console.Error.WriteLine($"Pominięta reguła: {problem.Message}");

        var accounts = config.Accounts
            .Where(a => a.Enabled)
            .Where(a => accountFilter is null || string.Equals(a.Address, accountFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (accounts.Count == 0)
        {
            Console.Error.WriteLine("Brak kont do sprawdzenia (wszystkie wyłączone albo żadne nie pasuje do --account).");
            return 2;
        }

        Console.WriteLine($"Reguły: {rules.ActiveMessageRules.Count} aktywne, {rules.TestMessageRules.Count} próbne, " +
            $"{rules.MarkOldReadRules.Count} „oznacz stare”{(dryRun ? " – TRYB PRÓBNY, nic nie zostanie zmienione" : "")}.");

        var connector = new ImapMailboxConnector();
        var checker = new AccountChecker(TimeProvider.System, connector.IsConnectionLoss);
        var options = new CheckOptions(new ScanScope.Window(days ?? config.LookBackDays), dryRun);
        var failed = rules.Problems.Count > 0;
        foreach (var account in accounts)
        {
            Console.WriteLine();
            Console.WriteLine($"== {account.Address} ==");
            try
            {
                await using var session = await connector.ConnectAsync(account, cancellationToken);
                var result = await checker.CheckAsync(session, rules, options, cancellationToken);
                Print(result);
                failed |= result.Errors.Count > 0;
            }
            catch (AuthenticationException e)
            {
                Console.WriteLine($"Logowanie odrzucone: {e.Message}");
                failed = true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Console.WriteLine($"Błąd: {e.GetType().Name}: {e.Message}");
                failed = true;
            }
        }

        return failed ? 1 : 0;
    }

    private static void Print(AccountCheckResult result)
    {
        var verb = result.DryRun ? "zostałoby przeniesionych" : "przeniesionych";
        Console.WriteLine($"Odebrane: {result.InboxCount} wiadomości, sprawdzono {result.Scanned}, do spamu {verb}: {result.Moved.Count}.");
        foreach (var hit in result.Moved)
            Console.WriteLine($"  SPAM  [{hit.RuleName}] {Format(hit.Message)}");
        foreach (var hit in result.TestMatches)
            Console.WriteLine($"  PRÓBA [{hit.RuleName}] {Format(hit.Message)}");
        foreach (var mark in result.MarkedRead)
        {
            var what = mark.Applied ? "oznaczono jako przeczytane" : "do oznaczenia (bez zmian)";
            Console.WriteLine($"  [{mark.RuleName}] nieprzeczytane starsze niż {mark.Days} dni: {mark.Count} – {what}.");
        }

        foreach (var error in result.Errors)
            Console.WriteLine($"  BŁĄD  {error}");
    }

    private static string Format(MessageInfo message) =>
        $"{message.Delivered?.ToLocalTime():yyyy-MM-dd HH:mm} {message}";
}
