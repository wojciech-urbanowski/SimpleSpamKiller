using SimpleSpamKiller.Cloud;
using SimpleSpamKiller.Core.Cloud;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// <c>enroll --config PLIK [--code KOD] [--new-key]</c> – rejestracja agenta w chmurze jednorazowym kodem od właściciela
/// (<c>cloud agent-code</c>, w etapie 4 – panel). Klucz prywatny zostaje w pliku obok konfiguracji; istniejący klucz jest
/// zachowany (hasła w chmurze dalej działają), chyba że <c>--new-key</c>.
/// </summary>
internal static class EnrollCommand
{
    public const string Usage =
        "  enroll --config PLIK [--code KOD] [--new-key]\n" +
        "              rejestracja agenta w chmurze kodem od właściciela (bez --code pyta o kod); klucz agenta zostaje\n" +
        "              zachowany, --new-key tworzy nowy (hasła w chmurze trzeba wtedy wpisać ponownie)";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? configPath = null;
        string? code = null;
        var newKey = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--code" when i + 1 < args.Length:
                    code = args[++i];
                    break;
                case "--new-key":
                    newKey = true;
                    break;
                default:
                    Console.Error.WriteLine($"Nieznana albo niepełna opcja: {args[i]}\n{Usage}");
                    return 2;
            }
        }

        if (configPath is null || !File.Exists(configPath))
        {
            Console.Error.WriteLine($"Brak pliku agenta (--config).\n{Usage}");
            return 2;
        }

        AgentCloudSettings settings;
        try
        {
            settings = AgentCloudSettings.Load(configPath);
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            Console.Write("Kod rejestracji: ");
            code = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(code))
            {
                Console.Error.WriteLine("Nie podano kodu.");
                return 2;
            }
        }

        var existing = newKey ? null : AgentFiles.ReadKey(settings.KeyPath);
        using var key = existing ?? AgentKeyPair.Generate();
        if (existing is null)
        {
            // Klucz zapisany przed rejestracją: w chmurze nigdy nie będzie klucza publicznego bez pary na dysku.
            AgentFiles.WriteSecret(settings.KeyPath, key.ExportPrivateKeyPem());
            Console.WriteLine($"Nowy klucz agenta: {key.Fingerprint} ({settings.KeyPath}).");
        }
        else
        {
            Console.WriteLine($"Klucz agenta bez zmian: {key.Fingerprint}.");
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        EnrollResult result;
        try
        {
            result = await SupabaseAgentApi.EnrollAsync(http, settings.Url, settings.PublishableKey, code, key.PublicKey, cancellationToken);
        }
        catch (CloudApiException e)
        {
            Console.Error.WriteLine($"Rejestracja nie powiodła się: {e.Message}");
            return 1;
        }

        if (!string.Equals(result.KeyFingerprint, key.Fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Chmura zapisała klucz {result.KeyFingerprint}, a agent ma {key.Fingerprint} – rejestracja niezgodna.");
            return 1;
        }

        AgentFiles.WriteSecret(settings.TokenPath, result.Token);
        Console.WriteLine($"Zarejestrowano agenta „{result.Name}” w {settings}. Token: {settings.TokenPath}.");
        if (existing is null)
            Console.WriteLine("Nowy klucz: hasła skrzynek i Gmaila w chmurze trzeba zaszyfrować tym kluczem (cloud import albo panel).");
        return 0;
    }
}
