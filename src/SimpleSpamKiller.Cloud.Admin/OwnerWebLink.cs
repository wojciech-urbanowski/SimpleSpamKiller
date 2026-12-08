using System.Text.RegularExpressions;

namespace SimpleSpamKiller.Cloud.Admin;

/// <summary>
/// Odnośnik do panelu WWW (ARCHITEKTURA.md, „Panel WWW”): adres strony i – we fragmencie – adres projektu Supabase i
/// klucz publikowalny: <c>https://…/SimpleSpamKiller/#url=…&amp;key=…</c>. Repozytorium jest publiczne, więc strona nie ma
/// adresu projektu w kodzie; dostaje go z tego odnośnika (fragment nie trafia do serwera strony) i zapamiętuje w
/// przeglądarce. Klucz publikowalny nie jest sekretem – dostęp chroni logowanie z TOTP i lista właścicieli.
/// </summary>
public sealed partial record OwnerWebLink(Uri Page, Uri ProjectUrl, string PublishableKey)
{
    /// <summary>Strona publikowana z tego repozytorium na GitHub Pages (<c>.github/workflows/pages.yml</c>).</summary>
    public const string DefaultPage = "https://wojciech-urbanowski.github.io/SimpleSpamKiller/";

    public string ToUri() =>
        $"{Page.GetLeftPart(UriPartial.Path)}#url={Uri.EscapeDataString(ProjectUrl.GetLeftPart(UriPartial.Authority))}" +
        $"&key={Uri.EscapeDataString(PublishableKey)}";

    /// <summary>Strona – HTTPS (albo HTTP na tym komputerze, do podglądu); projekt – https://&lt;id&gt;.supabase.co; klucz –
    /// publikowalny (tajnego nigdy).</summary>
    /// <exception cref="InvalidDataException">Zły adres strony albo projektu, klucz tajny zamiast publikowalnego.</exception>
    public static OwnerWebLink Create(string page, string projectUrl, string publishableKey)
    {
        if (!Uri.TryCreate(page.Trim(), UriKind.Absolute, out var pageUri)
            || !(pageUri.Scheme == Uri.UriSchemeHttps || (pageUri.Scheme == Uri.UriSchemeHttp && pageUri.IsLoopback))
            || pageUri.Query.Length > 0 || pageUri.Fragment.Length > 0 || pageUri.UserInfo.Length > 0)
            throw new InvalidDataException("Adres strony: https://… bez parametrów (http tylko na tym komputerze, do podglądu).");
        if (!Uri.TryCreate(projectUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var project) || project.Scheme != Uri.UriSchemeHttps
            || !ProjectHost().IsMatch(project.Host) || project.AbsolutePath != "/")
            throw new InvalidDataException("Adres projektu musi mieć postać https://<id projektu>.supabase.co.");
        var key = publishableKey.Trim();
        if (key.StartsWith("sb_secret_", StringComparison.Ordinal))
            throw new InvalidDataException("To klucz TAJNY – odnośnik niesie tylko klucz publikowalny (sb_publishable_…).");
        if (!PublishableKeyFormat().IsMatch(key))
            throw new InvalidDataException("Klucz publikowalny ma postać sb_publishable_… (Project Settings → API Keys).");
        return new(pageUri, project, key);
    }

    [GeneratedRegex("^[a-z0-9]{20}\\.supabase\\.co$")]
    private static partial Regex ProjectHost();

    [GeneratedRegex("^sb_publishable_[A-Za-z0-9_-]{1,200}$")]
    private static partial Regex PublishableKeyFormat();
}
