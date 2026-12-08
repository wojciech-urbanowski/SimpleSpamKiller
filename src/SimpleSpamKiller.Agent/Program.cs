using SimpleSpamKiller.Core;

// Polecenia agenta (run, check, enroll, stop, mail-preview, cloud …) dochodzą w kolejnych etapach – docs/ROADMAP.md.
return args switch
{
    [] or ["--help"] or ["-h"] or ["help"] => PrintHelp(),
    ["--version"] or ["version"] => PrintVersion(),
    _ => Unknown(args[0]),
};

static int PrintHelp()
{
    Console.WriteLine($"SimpleSpamKiller {AppInfo.Version} – przenosi spam ze skrzynek pocztowych według reguł z panelu WWW.");
    Console.WriteLine();
    Console.WriteLine("Użycie: simplespamkiller <polecenie>");
    Console.WriteLine();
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
