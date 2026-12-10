using SimpleSpamKiller.Core;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Instalacja na Pi (etap 5): zasady skryptów, których nie sprawdzi sama próba instalacji w CI – końce linii, zgodność
/// nazw między skryptami i programem, decyzje użytkownika (pora samoaktualizacji).
/// </summary>
public class DeployTests
{
    private static string Read(string path) => File.ReadAllText(RepoFiles.Find(path));

    [Theory]
    [InlineData("deploy/install-linux.sh")]
    [InlineData("deploy/test-install-linux.sh")]
    public void ShellScripts_HaveLfLineEndingsAndNoBom(string path)
    {
        var bytes = File.ReadAllBytes(RepoFiles.Find(path));

        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM w skrypcie bash");
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.StartsWith("#!/usr/bin/env bash\n", Read(path));
    }

    [Fact]
    public void Installer_MatchesProgramAndPackageNames()
    {
        var installer = Read("deploy/install-linux.sh");
        var package = Read("deploy/package-linux.ps1");

        Assert.Contains($"readonly DEFAULT_REPOSITORY='{AppInfo.Repository}'", installer);
        Assert.Contains("$packageName = \"SimpleSpamKiller-$Version-$Runtime.tar.gz\"", package);
        Assert.Contains("^SimpleSpamKiller-[0-9]+\\.[0-9]+\\.[0-9]+-${RUNTIME}\\.tar\\.gz$", installer);
        Assert.Contains("'agent.example.json'", package);
        Assert.Contains("$APP/agent.example.json", installer);
        Assert.Contains("run --config \"$CONFIG\" --data \"$DATA\"", installer);
        Assert.Contains("Microsoft\\\\.NETCore\\\\.App $major", installer);   // sam .NET Runtime, bez ASP.NET
        Assert.DoesNotContain("lebosaurus.dll", installer);
    }

    /// <summary>Decyzja użytkownika z 2026-12-10: samoaktualizacja jak w Glebosaurusie, kwadrans po nim (ten sam Pi).</summary>
    [Fact]
    public void AutoUpdate_RunsAt0345_AfterGlebosaurus()
    {
        Assert.Contains("readonly DAILY_CHECK='03:45'", Read("deploy/install-linux.sh"));
    }

    [Fact]
    public void ReleaseWorkflow_ChecksTagAgainstVersionAndTestsInstallOnArm64()
    {
        var workflow = Read(".github/workflows/release.yml");

        Assert.Contains("tags: ['v*']", workflow);
        Assert.Contains("nie zgadza się z wersją", workflow);
        Assert.Contains("runs-on: ubuntu-24.04-arm", workflow);
        Assert.Contains("install-linux.sh --no-systemd", workflow);
        Assert.Contains("deploy/test-install-linux.sh out/linux-old out/linux-new --systemd", Read(".github/workflows/ci.yml"));
    }
}
