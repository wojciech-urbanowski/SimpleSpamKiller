using System.Globalization;
using System.Net;
using System.Text;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Reports;

/// <summary>Agent w stopce raportu.</summary>
public sealed record AgentInfo(string Version, string Host, DateTimeOffset StartedAt, bool DryRun);

/// <summary>Wszystko, z czego powstaje raport dzienny.</summary>
/// <param name="Day">Dzień, którego dotyczy raport (pora raportu tego dnia).</param>
/// <param name="Accounts">Pilnowane konta (kolejność w raporcie); konta z dziennika spoza listy dochodzą na końcu.</param>
public sealed record ReportData(
    DateOnly Day,
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd,
    TimeZoneInfo TimeZone,
    IReadOnlyList<string> Accounts,
    IReadOnlyList<ActionRecord> Actions,
    IReadOnlyList<AccountStatus> Statuses,
    IReadOnlyList<RuleProblem> RuleProblems,
    int ActiveRules,
    int TestRules,
    AgentInfo Agent,
    IReadOnlyList<string>? ConfigProblems = null,
    string? ConfigStatus = null)
{
    /// <summary>Pominięte reguły i problemy konfiguracji (np. hasło zaszyfrowane dla innego klucza agenta) razem.</summary>
    public IReadOnlyList<string> AllConfigProblems => [.. RuleProblems.Select(p => p.Message), .. ConfigProblems ?? []];
}

/// <summary>
/// Raport dzienny: HTML pod wąski ekran telefonu (jedna kolumna do 480 px, kwadratowe karty w pastelowych kolorach, jak w
/// Glebosaurusie i LibrusNotifier) i wersja tekstowa. Dane wstawiane wyłącznie po zakodowaniu HTML.
/// </summary>
public static class DailyReportBuilder
{
    /// <summary>Najwięcej wiadomości na listę konta; reszta jako „i jeszcze N”.</summary>
    public const int MaxListedMessages = 50;

    private const string MovedColor = "#fde2e1";
    private const string TestColor = "#fff4cc";
    private const string MarkedColor = "#e3f0ff";
    private const string ProblemColor = "#ffd6d6";
    private const string OkColor = "#dff5e3";

    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public static ReportMessage Build(ReportData data)
    {
        var accounts = data.Accounts
            .Concat(data.Actions.Select(a => a.Account))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(address => Summarize(address, data))
            .ToList();

        var moved = accounts.Sum(a => a.Moved.Count);
        var test = accounts.Sum(a => a.Test.Count);
        var marked = accounts.Sum(a => a.Marked);
        var problems = accounts.Sum(a => a.Errors.Count + (a.Status is { IsHealthy: false } ? 1 : 0)) + data.AllConfigProblems.Count;

        var subject = new StringBuilder();
        if (data.Agent.DryRun)
            subject.Append("[tryb próbny] ");
        subject.Append(CultureInfo.InvariantCulture, $"SimpleSpamKiller {data.Day:dd.MM}: wycięto {moved}");
        if (test > 0)
            subject.Append(CultureInfo.InvariantCulture, $", próbne {test}");
        if (problems > 0)
            subject.Append(CultureInfo.InvariantCulture, $" – problemy: {problems}");

        return new ReportMessage(subject.ToString(), Html(data, accounts, moved, test, marked, problems), Text(data, accounts, moved, test, marked));
    }

    private sealed record ErrorGroup(string Message, int Count, DateTimeOffset First, DateTimeOffset Last);

    private sealed record AccountSummary(
        string Address,
        AccountStatus? Status,
        IReadOnlyList<ActionRecord> Moved,
        IReadOnlyList<ActionRecord> Test,
        int Marked,
        bool MarkedDryRun,
        IReadOnlyList<ErrorGroup> Errors);

    private static AccountSummary Summarize(string address, ReportData data)
    {
        var actions = data.Actions.Where(a => string.Equals(a.Account, address, StringComparison.OrdinalIgnoreCase)).ToList();
        var markedActions = actions.Where(a => a.Kind == ActionKind.MarkedRead).ToList();
        var errors = actions.Where(a => a.Kind == ActionKind.Error)
            .GroupBy(a => a.Message ?? string.Empty)
            .Select(g => new ErrorGroup(g.Key, g.Count(), g.Min(a => a.At), g.Max(a => a.At)))
            .OrderBy(g => g.First)
            .ToList();
        return new AccountSummary(
            address,
            data.Statuses.FirstOrDefault(s => string.Equals(s.Address, address, StringComparison.OrdinalIgnoreCase)),
            actions.Where(a => a.Kind == ActionKind.Moved).OrderBy(a => a.At).ToList(),
            actions.Where(a => a.Kind == ActionKind.TestMatch).OrderBy(a => a.At).ToList(),
            markedActions.Sum(a => a.Count),
            markedActions.Count > 0 && markedActions.All(a => a.DryRun),
            errors);
    }

    private static string Html(ReportData data, IReadOnlyList<AccountSummary> accounts, int moved, int test, int marked, int problems)
    {
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"pl\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"></head>")
            .Append("<body style=\"margin:0;padding:0;background:#f3f3f6;font-family:-apple-system,'Segoe UI',Roboto,Arial,sans-serif;color:#222;\">")
            .Append("<div style=\"max-width:480px;margin:0 auto;padding:12px;\">");

        html.Append("<h1 style=\"font-size:20px;margin:4px 0;\">Raport dzienny – ").Append(E(data.Day.ToString("d MMMM yyyy", Polish))).Append("</h1>");
        html.Append("<p style=\"margin:0 0 12px;color:#666;font-size:13px;\">")
            .Append(E($"od {Time(data, data.PeriodStart, withDate: true)} do {Time(data, data.PeriodEnd, withDate: true)}"));
        if (data.Agent.DryRun)
            html.Append(" · <b>tryb próbny – nic nie zostało przeniesione</b>");
        html.Append("</p>");

        html.Append("<table role=\"presentation\" style=\"width:100%;border-collapse:separate;border-spacing:6px 0;margin:0 -6px 12px;\"><tr>");
        Tile(html, "Wycięte", moved, MovedColor);
        Tile(html, "Próbne", test, TestColor);
        Tile(html, "Przeczytane", marked, MarkedColor);
        Tile(html, "Problemy", problems, problems > 0 ? ProblemColor : OkColor);
        html.Append("</tr></table>");

        foreach (var account in accounts)
            AccountCard(html, data, account);

        if (data.AllConfigProblems.Count > 0)
        {
            Card(html, ProblemColor);
            html.Append("<b>Problemy konfiguracji</b>");
            foreach (var problem in data.AllConfigProblems)
                Line(html, problem);
            html.Append("</div>");
        }

        var source = data.ConfigStatus is null ? "" : $" Konfiguracja: {data.ConfigStatus}.";
        html.Append("<p style=\"color:#888;font-size:12px;margin:16px 0 4px;\">")
            .Append(E($"SimpleSpamKiller {data.Agent.Version} na {data.Agent.Host}, pracuje od {Time(data, data.Agent.StartedAt, withDate: true)}. " +
                $"Reguły: aktywne {data.ActiveRules}, próbne {data.TestRules}.{source}"))
            .Append("</p></div></body></html>");
        return html.ToString();
    }

    private static void AccountCard(StringBuilder html, ReportData data, AccountSummary account)
    {
        var healthy = account.Status?.IsHealthy ?? true;
        Card(html, healthy ? OkColor : ProblemColor);
        html.Append("<div style=\"font-size:16px;font-weight:700;word-break:break-all;\">").Append(E(account.Address)).Append("</div>");
        html.Append("<div style=\"font-size:13px;color:#555;margin:2px 0 8px;\">").Append(E(StatusText(data, account.Status))).Append("</div>");

        Section(html, data, $"Wycięte ({account.Moved.Count})", account.Moved, MovedColor);
        Section(html, data, $"Reguły próbne ({account.Test.Count})", account.Test, TestColor);
        if (account.Marked > 0)
        {
            Block(html, MarkedColor);
            html.Append(E(account.MarkedDryRun
                ? $"Stare nieprzeczytane do oznaczenia (bez zmian): {account.Marked}"
                : $"Stare nieprzeczytane oznaczone jako przeczytane: {account.Marked}"));
            html.Append("</div>");
        }

        if (account.Errors.Count > 0)
        {
            Block(html, ProblemColor);
            html.Append("<b>Problemy</b>");
            foreach (var error in account.Errors)
                Line(html, ErrorText(data, error));
            html.Append("</div>");
        }

        if (account.Moved.Count == 0 && account.Test.Count == 0 && account.Marked == 0 && account.Errors.Count == 0)
            html.Append("<div style=\"font-size:13px;color:#555;\">Nic do zrobienia.</div>");
        html.Append("</div>");
    }

    private static void Section(StringBuilder html, ReportData data, string title, IReadOnlyList<ActionRecord> items, string color)
    {
        if (items.Count == 0)
            return;
        Block(html, color);
        html.Append("<b>").Append(E(title)).Append("</b>");
        foreach (var item in items.Take(MaxListedMessages))
        {
            html.Append("<div style=\"margin-top:6px;font-size:13px;line-height:1.35;\">")
                .Append("<span style=\"color:#666;\">").Append(E(Time(data, item.Delivered ?? item.At, withDate: false))).Append("</span> ")
                .Append("<b>").Append(E(item.Sender ?? "")).Append("</b><br>")
                .Append(E(string.IsNullOrWhiteSpace(item.Subject) ? "(bez tematu)" : item.Subject))
                .Append("<br><span style=\"color:#666;font-size:12px;\">").Append(E(item.RuleName ?? item.RuleId ?? "")).Append("</span></div>");
        }

        if (items.Count > MaxListedMessages)
            Line(html, $"… i jeszcze {items.Count - MaxListedMessages}");
        html.Append("</div>");
    }

    private static void Tile(StringBuilder html, string label, int value, string color) =>
        html.Append("<td style=\"background:").Append(color).Append(";padding:8px 4px;text-align:center;width:25%;\">")
            .Append("<div style=\"font-size:22px;font-weight:700;\">").Append(value.ToString(CultureInfo.InvariantCulture)).Append("</div>")
            .Append("<div style=\"font-size:11px;color:#444;\">").Append(E(label)).Append("</div></td>");

    private static void Card(StringBuilder html, string color) =>
        html.Append("<div style=\"background:#fff;border-left:6px solid ").Append(color).Append(";padding:10px 12px;margin:0 0 12px;\">");

    private static void Block(StringBuilder html, string color) =>
        html.Append("<div style=\"background:").Append(color).Append(";padding:8px 10px;margin:6px 0;font-size:14px;\">");

    private static void Line(StringBuilder html, string text) =>
        html.Append("<div style=\"margin-top:4px;font-size:13px;\">").Append(E(text)).Append("</div>");

    private static string Text(ReportData data, IReadOnlyList<AccountSummary> accounts, int moved, int test, int marked)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Raport dzienny SimpleSpamKiller – {data.Day.ToString("d MMMM yyyy", Polish)}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Od {Time(data, data.PeriodStart, true)} do {Time(data, data.PeriodEnd, true)}{(data.Agent.DryRun ? " (tryb próbny)" : "")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Wycięte: {moved}, próbne: {test}, oznaczone jako przeczytane: {marked}");
        foreach (var account in accounts)
        {
            text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"== {account.Address} ==").AppendLine(StatusText(data, account.Status));
            foreach (var item in account.Moved.Take(MaxListedMessages))
                text.AppendLine(CultureInfo.InvariantCulture, $"  SPAM  {Time(data, item.Delivered ?? item.At, false)} {item.Sender} – {item.Subject} [{item.RuleName}]");
            foreach (var item in account.Test.Take(MaxListedMessages))
                text.AppendLine(CultureInfo.InvariantCulture, $"  PRÓBA {Time(data, item.Delivered ?? item.At, false)} {item.Sender} – {item.Subject} [{item.RuleName}]");
            if (account.Marked > 0)
                text.AppendLine(CultureInfo.InvariantCulture, $"  Stare nieprzeczytane: {account.Marked}{(account.MarkedDryRun ? " (bez zmian)" : "")}");
            foreach (var error in account.Errors)
                text.AppendLine(CultureInfo.InvariantCulture, $"  BŁĄD  {ErrorText(data, error)}");
        }

        foreach (var problem in data.AllConfigProblems)
            text.AppendLine(CultureInfo.InvariantCulture, $"Problem konfiguracji: {problem}");
        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"SimpleSpamKiller {data.Agent.Version} na {data.Agent.Host}");
        if (data.ConfigStatus is not null)
            text.AppendLine(CultureInfo.InvariantCulture, $"Konfiguracja: {data.ConfigStatus}");
        return text.ToString();
    }

    private static string StatusText(ReportData data, AccountStatus? status)
    {
        if (status is null)
            return "Brak danych o koncie (nie było jeszcze sprawdzenia).";
        if (status.IsHealthy)
        {
            var last = status.LastSuccess is { } success ? $", ostatnie sprawdzenie {Time(data, success, withDate: false)}" : "";
            return $"Działa – {status.Mode}{last}.";
        }

        var since = status.FailingSince is { } failing ? $" od {Time(data, failing, withDate: true)}" : "";
        return $"NIE DZIAŁA{since} (prób: {status.ConsecutiveFailures}): {status.LastError}";
    }

    private static string ErrorText(ReportData data, ErrorGroup error) => error.Count == 1
        ? $"{Time(data, error.First, withDate: false)} {error.Message}"
        : $"{error.Count}× ({Time(data, error.First, withDate: false)}–{Time(data, error.Last, withDate: false)}) {error.Message}";

    private static string Time(ReportData data, DateTimeOffset at, bool withDate)
    {
        var local = TimeZoneInfo.ConvertTime(at, data.TimeZone);
        var sameDay = DateOnly.FromDateTime(local.DateTime) == data.Day;
        return withDate || !sameDay
            ? local.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
