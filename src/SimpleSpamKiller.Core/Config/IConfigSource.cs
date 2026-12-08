using Microsoft.Extensions.Logging;

namespace SimpleSpamKiller.Core.Config;

/// <summary>Skąd agent bierze konfigurację: lokalny plik (etap 2) albo chmura (etap 3).</summary>
public interface IConfigSource
{
    /// <summary>Opis do dziennika (np. ścieżka pliku).</summary>
    string Description { get; }

    /// <summary>Stan źródła do raportu (np. wersja konfiguracji i ostatni kontakt z chmurą).</summary>
    string StatusText { get; }

    /// <summary>Nowa konfiguracja, gdy się zmieniła od ostatniego wywołania (pierwsze wywołanie – zawsze); inaczej null.</summary>
    Task<AgentConfig?> LoadIfChangedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Konfiguracja z lokalnego pliku, wczytywana na nowo po zmianie pliku (czas zapisu, rozmiar). Błędny plik nie zatrzymuje
/// agenta: zostaje poprzednia konfiguracja, a błąd trafia do dziennika (raz na zmianę pliku).
/// </summary>
public sealed class LocalFileConfigSource(string path, ILogger logger) : IConfigSource
{
    private (DateTime WriteTime, long Length)? _seen;

    public string Description => path;

    public string StatusText => $"plik {Path.GetFileName(path)}";

    public Task<AgentConfig?> LoadIfChangedAsync(CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            if (_seen is not null)
                logger.LogError("Plik konfiguracji zniknął: {Path} – zostaje poprzednia konfiguracja.", path);
            _seen = (DateTime.MinValue, -1);
            return Task.FromResult<AgentConfig?>(null);
        }

        var stamp = (file.LastWriteTimeUtc, file.Length);
        if (_seen == stamp)
            return Task.FromResult<AgentConfig?>(null);
        _seen = stamp;

        try
        {
            return Task.FromResult<AgentConfig?>(LocalConfigLoader.Load(path));
        }
        catch (Exception e) when (e is ConfigException or IOException)
        {
            logger.LogError("Konfiguracja z {Path} odrzucona: {Error} – zostaje poprzednia.", path, e.Message);
            return Task.FromResult<AgentConfig?>(null);
        }
    }
}
