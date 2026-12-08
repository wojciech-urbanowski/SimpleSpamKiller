using System.Text;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>
/// Porównania tekstu w regułach: bez rozróżniania wielkości liter, po normalizacji Unicode NFC, z twardą spacją
/// (U+00A0) jak zwykłą. Spacje na brzegach szukanego tekstu się liczą (przykład: <c>" /o2"</c>).
/// </summary>
public static class TextMatch
{
    public static string Normalize(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace(' ', ' ').Normalize(NormalizationForm.FormC);

    public static bool Contains(string? text, string fragment) =>
        Normalize(text).Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase);

    /// <summary>Koniec tekstu (bez końcowych białych znaków tekstu) równa się fragmentowi.</summary>
    public static bool EndsWith(string? text, string fragment) =>
        Normalize(text).TrimEnd().EndsWith(Normalize(fragment), StringComparison.OrdinalIgnoreCase);

    public static bool AddressEquals(string address, string normalizedAddress) =>
        string.Equals(address.Trim(), normalizedAddress, StringComparison.OrdinalIgnoreCase);

    /// <summary>Adres jest w domenie albo jej poddomenie (<c>a@x.przyklad.pl</c> pasuje do <c>przyklad.pl</c>).</summary>
    public static bool InDomain(string address, string normalizedDomain)
    {
        var at = address.LastIndexOf('@');
        if (at < 0)
            return false;
        var domain = address[(at + 1)..].Trim().TrimEnd('.');
        return domain.Equals(normalizedDomain, StringComparison.OrdinalIgnoreCase)
            || domain.EndsWith("." + normalizedDomain, StringComparison.OrdinalIgnoreCase);
    }

    public static bool AnySender(IMessageView message, Func<MessageSender, bool> predicate) => message.From.Any(predicate);
}
