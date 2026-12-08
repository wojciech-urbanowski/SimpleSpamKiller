using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SimpleSpamKiller.Cloud.Admin;
using SimpleSpamKiller.Core.Cloud;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Panel WWW (<c>web/</c>, etap 4) – zasady, których nie sprawdzi przeglądarka w CI (wzorzec z Glebosaurusa): CSP bez
/// skryptów inline, dane tylko jako tekst, funkcje SQL wołane przez stronę są w migracjach i mają uprawnienia, odnośnik
/// z adresem projektu, publikacja na Pages, zgodność szyfrowania haseł z programem.
/// </summary>
public sealed partial class WebPanelTests
{
    private const string Project = "https://abcdefghijklmnopqrst.supabase.co";

    private static readonly string Root = Path.GetDirectoryName(RepoFiles.Find("SimpleSpamKiller.slnx"))!;
    private static readonly string Web = Path.Combine(Root, "web");

    // ---- odnośnik ------------------------------------------------------------------------------------------------

    [Fact]
    public void WebLink_CarriesProjectAndKeyInFragment()
    {
        var link = OwnerWebLink.Create(OwnerWebLink.DefaultPage, Project + "/", " sb_publishable_AbC-12_x ");

        Assert.Equal("https://wojciech-urbanowski.github.io/SimpleSpamKiller/#url=https%3A%2F%2Fabcdefghijklmnopqrst.supabase.co&key=sb_publishable_AbC-12_x",
            link.ToUri());
        Assert.StartsWith("http://127.0.0.1:8483/#url=", OwnerWebLink.Create("http://127.0.0.1:8483/", Project, "sb_publishable_x").ToUri());
    }

    [Theory]
    [InlineData("https://example.com/strona/", "https://example.com/", "sb_publishable_x")]         // nie projekt Supabase
    [InlineData("https://example.com/strona/", Project, "sb_secret_x")]                             // klucz tajny – nigdy
    [InlineData("http://example.com/strona/", Project, "sb_publishable_x")]                         // strona bez HTTPS
    [InlineData("https://example.com/strona/?a=1", Project, "sb_publishable_x")]
    [InlineData("https://user:haslo@example.com/", Project, "sb_publishable_x")]
    [InlineData("strona", Project, "sb_publishable_x")]
    public void WebLink_WithWrongData_IsRejected(string page, string project, string key)
    {
        Assert.Throws<InvalidDataException>(() => OwnerWebLink.Create(page, project, key));
    }

    // ---- pliki strony ---------------------------------------------------------------------------------------------

    public static TheoryData<string> Pages() => [.. Directory.GetFiles(Web, "*.html").Select(f => Path.GetFileName(f))];

    [Theory]
    [MemberData(nameof(Pages))]
    public void Page_HasStrictCspAndNoInlineCode(string page)
    {
        var html = File.ReadAllText(Path.Combine(Web, page));

        var csp = CspMeta().Match(html);
        Assert.True(csp.Success, "brak <meta http-equiv=\"Content-Security-Policy\">");
        var policy = csp.Groups[1].Value;
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("connect-src 'self' https://*.supabase.co;", policy);
        Assert.Contains("base-uri 'none'", policy);
        Assert.Contains("form-action 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.Contains("<meta name=\"referrer\" content=\"no-referrer\">", html);
        Assert.DoesNotMatch(new Regex("<script(?![^>]*\\bsrc=)", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex("\\son[a-z]+=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex("style=", RegexOptions.IgnoreCase), html);
        Assert.Contains("<script type=\"module\" src=\"", html);
    }

    [Fact]
    public void EveryPageInNavigationExists()
    {
        var shell = File.ReadAllText(Path.Combine(Web, "shell.js"));
        var linked = NavigationPage().Matches(shell).Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(Directory.GetFiles(Web, "*.html").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal),
            linked.Order(StringComparer.Ordinal));
    }

    public static TheoryData<string> Scripts() => [.. Directory.GetFiles(Web, "*.js").Select(f => Path.GetFileName(f))];

    /// <summary>Dane z bazy (adresy, nazwy reguł, błędy od agenta) nie mogą stać się kodem: tylko textContent i append.</summary>
    [Theory]
    [MemberData(nameof(Scripts))]
    public void Script_NeverInsertsHtml(string script)
    {
        var code = File.ReadAllText(Path.Combine(Web, script));

        foreach (var forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function", "setAttribute('style'" })
            Assert.DoesNotContain(forbidden, code);
        foreach (Match import in ImportFrom().Matches(code))
            Assert.Matches("^\\./(vendor/)?[a-z-]+\\.js$", import.Groups[1].Value);
    }

    /// <summary>Biblioteka QR jest wgrana bez zmian (qrcode-generator 2.0.4, dist/qrcode.mjs) – THIRD-PARTY-NOTICES.md.</summary>
    [Fact]
    public void VendoredQrLibrary_IsUnmodified()
    {
        var text = File.ReadAllText(Path.Combine(Web, "vendor", "qrcode.js")).ReplaceLineEndings("\n");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        Assert.Equal("ea91d7118a5395289170da848b7c6758b996163bfbccf312591ab65a4911b7c0", hash);
        Assert.Contains("qrcode-generator", File.ReadAllText(Path.Combine(Root, "THIRD-PARTY-NOTICES.md")));
        Assert.True(File.Exists(Path.Combine(Root, "licenses", "qrcode-generator-MIT.txt")));
    }

    [Fact]
    public void RequiredMigration_Exists_AndDefinesEveryOwnerFunctionThePageCalls()
    {
        var shell = File.ReadAllText(Path.Combine(Web, "shell.js"));
        var required = RequiredMigration().Match(shell).Groups[1].Value;
        var migrations = Directory.GetFiles(Path.Combine(Root, "supabase", "migrations"), "*.sql").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(required, Path.GetFileName(migrations[^1])[..14]);   // strona wymaga najnowszej migracji

        var defined = string.Concat(migrations.Select(File.ReadAllText));
        // Wywołania wprost (cloud.rpc('…')) i przez zapis z wersją (save(cloud, state, 'owner_…', …)).
        var called = Directory.GetFiles(Web, "*.js")
            .SelectMany(f => RpcCall().Matches(File.ReadAllText(f)).Concat(OwnerName().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value))
            .Distinct().ToList();
        Assert.Contains("owner_config", called);
        Assert.Contains("owner_account_save", called);
        foreach (var function in called)
        {
            Assert.StartsWith("owner_", function);
            Assert.Matches($"function public\\.{function}\\(", defined);
            Assert.Contains($"grant execute on function public.{function}(", defined);
        }
    }

    [Fact]
    public void PagesWorkflow_PublishesWebDirectoryOnPushToMain()
    {
        var workflow = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "pages.yml"));

        Assert.Contains("path: web", workflow);
        Assert.Contains("branches: [main]", workflow);
        Assert.Contains("paths: ['web/**'", workflow);   // decyzja 2026-12-08: po każdym pushu w web/
        Assert.Contains("workflow_dispatch", workflow);
    }

    /// <summary>
    /// Szyfrowanie w przeglądarce (web/crypto.js, WebCrypto) daje szyfrogram, który agent odszyfrowuje (RSA-OAEP SHA-256),
    /// i ten sam odcisk klucza. Wymaga Node (jest w CI); bez Node – pominięty (w przeglądarce sprawdzone podglądem).
    /// </summary>
    [Fact]
    public async Task BrowserEncryption_DecryptsWithAgentKey()
    {
        var node = FindOnPath(OperatingSystem.IsWindows() ? "node.exe" : "node");
        Assert.SkipWhen(node is null, "Brak Node na tym komputerze – zgodność szyfrowania sprawdza CI.");
        const string password = "Zażółć-gęślą jaźń 123!";

        var start = new ProcessStartInfo(node!) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in new[] { Path.Combine(Root, "tests", "web", "encrypt.mjs"), Path.Combine(Web, "crypto.js"), TestKeys.Agent.PublicKey, password })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, error);

        using var result = JsonDocument.Parse(output);
        Assert.Equal(TestKeys.Agent.Fingerprint, result.RootElement.GetProperty("fingerprint").GetString());
        Assert.Equal(TestKeys.Agent.Fingerprint, result.RootElement.GetProperty("key").GetString());
        Assert.Equal(password, TestKeys.Agent.TryDecrypt(result.RootElement.GetProperty("enc").GetString()!));
    }

    [Fact]
    public void BrowserLimitMatchesAgentLimit()
    {
        var code = File.ReadAllText(Path.Combine(Web, "crypto.js"));

        Assert.Contains($"MAX_PASSWORD_BYTES = {AgentKeys.MaxPlaintextBytes};", code);
    }

    private static string? FindOnPath(string file) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);

    [GeneratedRegex("<meta http-equiv=\"Content-Security-Policy\" content=\"([^\"]+)\">")]
    private static partial Regex CspMeta();

    [GeneratedRegex("from '([^']+)'")]
    private static partial Regex ImportFrom();

    [GeneratedRegex("REQUIRED_MIGRATION = '([0-9]{14})'")]
    private static partial Regex RequiredMigration();

    [GeneratedRegex("\\.rpc\\('([a-z_]+)'")]
    private static partial Regex RpcCall();

    [GeneratedRegex("\\['([a-z]+\\.html)', '")]
    private static partial Regex NavigationPage();

    [GeneratedRegex("'(owner_[a-z_]+)'")]
    private static partial Regex OwnerName();
}
