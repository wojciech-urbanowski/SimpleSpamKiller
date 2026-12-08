namespace SimpleSpamKiller.Agent;

/// <summary>
/// Jedna instancja <c>run</c> na katalog danych: plik blokady otwarty bez współdzielenia (na Linuksie <c>flock</c>) – działa
/// także między usługą systemd a terminalem, w przeciwieństwie do nazwanego muteksu (wzorzec z Glebosaurusa).
/// </summary>
internal sealed class InstanceLock : IDisposable
{
    public const string FileName = "simplespamkiller.run.lock";

    private readonly FileStream _stream;

    private InstanceLock(FileStream stream) => _stream = stream;

    /// <summary>Blokada albo null, gdy trzyma ją inny proces.</summary>
    public static InstanceLock? TryAcquire(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var stream = new FileStream(Path.Combine(dataDirectory, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new InstanceLock(stream);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
