using System.Globalization;
using System.Text.Json;
using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Cloud;

/// <summary>
/// Konfiguracja z chmury → model agenta: hasła odszyfrowane kluczem prywatnym agenta (tylko w pamięci). Hasło, którego
/// nie da się użyć, nie zatrzymuje reszty – konto dostaje <see cref="AccountConfig.PasswordProblem"/>, a nadawca raportu
/// znika z konfiguracji z opisem w <see cref="AgentConfig.Problems"/>.
/// </summary>
public static class CloudConfigMapper
{
    public static AgentConfig Map(CloudConfigDocument document, AgentKeyPair key)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(key);
        var problems = new List<string>();

        var accounts = document.Accounts.Select(a =>
        {
            var (password, problem) = Decrypt(a.PasswordEnc, a.PasswordKey, key, $"Konto {a.Address}");
            return new AccountConfig(
                a.Address.Trim(),
                string.IsNullOrWhiteSpace(a.Login) ? null : a.Login.Trim(),
                password ?? string.Empty,
                a.Provider,
                string.IsNullOrWhiteSpace(a.SpamFolder) ? null : a.SpamFolder.Trim(),
                a.IntervalMinutes,
                a.Idle,
                a.Enabled,
                problem);
        }).ToList();

        var rules = document.Rules.Select(r => new RuleInstanceConfig(
            r.Id,
            r.Definition,
            r.Name,
            r.Mode switch
            {
                "active" => RuleMode.Active,
                "test" => RuleMode.Test,
                _ => RuleMode.Off,
            },
            (r.Parameters ?? []).ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value), StringComparer.Ordinal))).ToList();

        ReportConfig? report = null;
        if (document.Report is { Recipients.Count: > 0 } cloudReport)
        {
            if (!TimeOnly.TryParseExact(cloudReport.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                problems.Add($"Pora raportu „{cloudReport.Time}” ma złą postać – raport o {ReportConfig.DefaultTime:HH\\:mm}.");
                time = ReportConfig.DefaultTime;
            }

            var timeZone = cloudReport.TimeZone;
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
            {
                problems.Add($"Nieznana strefa czasowa raportu „{timeZone}” – użyta {ReportConfig.DefaultTimeZoneId}.");
                timeZone = ReportConfig.DefaultTimeZoneId;
            }

            report = new ReportConfig(time, timeZone, cloudReport.Recipients);
        }

        GmailConfig? gmail = null;
        if (document.Gmail is { } cloudGmail)
        {
            var (password, problem) = Decrypt(cloudGmail.PasswordEnc, cloudGmail.PasswordKey, key, $"Hasło aplikacji nadawcy {cloudGmail.Address}");
            if (problem is null)
                gmail = new GmailConfig(cloudGmail.Address, password!.Replace(" ", string.Empty, StringComparison.Ordinal));
            else
                problems.Add(problem + " Raport nie wyjdzie.");
        }

        return new AgentConfig(accounts, rules, document.LookBackDays, report, gmail, problems);
    }

    private static (string? Password, string? Problem) Decrypt(string? ciphertext, string? keyFingerprint, AgentKeyPair key, string what)
    {
        if (string.IsNullOrEmpty(ciphertext))
            return (null, $"{what}: brak hasła – ustaw je w panelu.");
        if (!string.Equals(keyFingerprint, key.Fingerprint, StringComparison.OrdinalIgnoreCase))
            return (null, $"{what}: hasło zaszyfrowano dla innego klucza agenta ({keyFingerprint}, ten agent: {key.Fingerprint}) – wpisz je ponownie w panelu.");
        var password = key.TryDecrypt(ciphertext);
        return password is null
            ? (null, $"{what}: nie da się odszyfrować hasła – wpisz je ponownie w panelu.")
            : (password, null);
    }
}
