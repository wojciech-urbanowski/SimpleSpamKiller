namespace SimpleSpamKiller.Tests;

/// <summary>Pliki repozytorium (wzory, dokumentacja, skrypty) – szukane w górę od katalogu testów.</summary>
internal static class RepoFiles
{
    public static string Find(string relativePath)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(Path.Combine(dir.FullName, "SimpleSpamKiller.slnx")) && File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException($"Nie znaleziono pliku repozytorium: {relativePath}");
    }
}
