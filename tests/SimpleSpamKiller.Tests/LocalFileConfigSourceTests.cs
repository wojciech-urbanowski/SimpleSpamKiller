using Microsoft.Extensions.Logging.Abstractions;
using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Tests;

public sealed class LocalFileConfigSourceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ssk-config-{Guid.NewGuid():N}.json");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task ReloadsOnlyAfterChangeAndKeepsOldOnInvalidFile()
    {
        var source = new LocalFileConfigSource(_path, NullLogger.Instance);
        Write(7);

        Assert.Equal(7, (await source.LoadIfChangedAsync(Token))!.LookBackDays);
        Assert.Null(await source.LoadIfChangedAsync(Token));

        Write(14);
        Assert.Equal(14, (await source.LoadIfChangedAsync(Token))!.LookBackDays);

        await File.WriteAllTextAsync(_path, "{ to nie jest json", Token);
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddMinutes(1));
        Assert.Null(await source.LoadIfChangedAsync(Token));
    }

    [Fact]
    public void ReportAndGmailSectionsAreRead()
    {
        var config = LocalConfigLoader.Parse("""
            { "report": { "time": "21:30", "timeZone": "Europe/Warsaw", "recipients": [ "ja@example.com", "JA@example.com" ] },
              "gmail": { "address": "nadawca@example.com", "appPassword": "abcd efgh ijkl mnop" } }
            """);

        Assert.Equal(new TimeOnly(21, 30), config.Report!.Time);
        Assert.Equal(["ja@example.com"], config.Report.Recipients);
        Assert.Equal("abcdefghijklmnop", config.Gmail!.AppPassword);
        Assert.DoesNotContain("abcd", config.Gmail.ToString());
    }

    [Theory]
    [InlineData("""{ "report": { "time": "25:00", "recipients": ["a@b.pl"] } }""", "GG:MM")]
    [InlineData("""{ "report": { "timeZone": "Europe/Atlantyda", "recipients": ["a@b.pl"] } }""", "strefa")]
    [InlineData("""{ "report": { "recipients": [] } }""", "co najmniej")]
    [InlineData("""{ "gmail": { "address": "a@b.pl", "appPassword": "  " } }""", "puste")]
    public void InvalidReportOrGmailIsRejected(string json, string expectedFragment)
    {
        var error = Assert.Throws<ConfigException>(() => LocalConfigLoader.Parse(json));

        Assert.Contains(expectedFragment, error.Message);
    }

    private void Write(int lookBackDays)
    {
        File.WriteAllText(_path, $$"""{ "lookBackDays": {{lookBackDays}} }""");
        // Zapis w tej samej sekundzie mógłby mieć ten sam czas – przesunięcie gwarantuje, że źródło zobaczy zmianę.
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddSeconds(lookBackDays));
    }
}
