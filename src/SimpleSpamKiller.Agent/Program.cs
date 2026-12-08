using System.Text;
using SimpleSpamKiller.Agent;
using SimpleSpamKiller.Core;

// Polecenia run, enroll, stop, mail-preview i cloud … dochodzą w kolejnych etapach – docs/ROADMAP.md.
// Polskie znaki także w konsoli Windows (na Linuksie UTF-8 i tak jest domyślne).
Console.OutputEncoding = Encoding.UTF8;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    return args switch
    {
        [] or ["--help"] or ["-h"] or ["help"] => PrintHelp(),
        ["--version"] or ["version"] => PrintVersion(),
        ["check", .. var rest] => await CheckCommand.RunAsync(rest, cancellation.Token),
        _ => Unknown(args[0]),
    };
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Przerwano.");
    return 130;
}

static int PrintHelp()
{
    Console.WriteLine($"SimpleSpamKiller {AppInfo.Version} – przenosi spam ze skrzynek pocztowych według reguł z panelu WWW.");
    Console.WriteLine();
    Console.WriteLine("Użycie: simplespamkiller <polecenie>");
    Console.WriteLine();
    Console.WriteLine(CheckCommand.Usage);
    Console.WriteLine("  --version   wersja programu");
    Console.WriteLine("  --help      ta pomoc");
    Console.WriteLine();
    Console.WriteLine($"Opis i plan prac: https://github.com/{AppInfo.Repository}");
    return 0;
}

static int PrintVersion()
{
    Console.WriteLine(AppInfo.Version);
    return 0;
}

static int Unknown(string command)
{
    Console.Error.WriteLine($"Nieznane polecenie: {command}. Lista poleceń: simplespamkiller --help");
    return 2;
}
