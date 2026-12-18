using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Reports;

/// <summary>Dane pokazowe raportu – do podglądu wyglądu (<c>mail-preview --sample</c>) i testów; bez prawdziwych adresów.</summary>
public static class ReportSamples
{
    public static ReportData Create(DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);
        var start = now.AddDays(-1);
        const string first = "jan.kowalski@o2.example";
        const string second = "anna.nowak@o2.example";
        var actions = new List<ActionRecord>
        {
            Moved(now.AddHours(-20), first, "Reklamy o2", "Play /o2 <o2@o2.pl>", "Wybierz abonament 5G 20 zł taniej tylko online!"),
            Moved(now.AddHours(-15), first, "Reklamy o2", "Mazda Polska /o2 <o2@o2.pl>", "Mazda CX-60 z kosztami finansowania od 0%"),
            Moved(now.AddHours(-9), first, "Czarna lista – domeny", "Szkolenia on-line <subskrypcje@podatki.biz>", "Już jutro: zmiany w JPK CIT"),
            Moved(now.AddHours(-3), second, "Fałszywe OLX ze skracaczami linków", "OLX <noreply@olx.pl>", "Potwierdź odbiór płatności za ogłoszenie"),
            new(now.AddHours(-7), first, ActionKind.TestMatch, "lottery", "Loterie (na próbę)", "Zespół Rewards Vault <noreply@ys.example>",
                "Dziś może być Twój szczęśliwy dzień!", now.AddHours(-7)),
            new(now.AddHours(-12), first, ActionKind.MarkedRead, "old-unread", "Stare nieprzeczytane", Count: 14),
            new(now.AddHours(-2), second, ActionKind.Error, Message: "Logowanie odrzucone: Logowanie nie powiodło się."),
            new(now.AddHours(-1), second, ActionKind.Error, Message: "Logowanie odrzucone: Logowanie nie powiodło się."),
        };
        // Przerwa dłuższa niż AccountWorker.BriefOutage – krótszych w raporcie nie ma.
        actions.AddRange(new[] { 0, 1, 3, 8, 18 }.Select(minute => new ActionRecord(
            now.AddHours(-6).AddMinutes(minute), second, ActionKind.Error, Message: "IOException: Połączenie zostało przerwane przez serwer.")));
        var statuses = new List<AccountStatus>
        {
            new(first, "IDLE, pełne sprawdzenie co 2 min", now.AddMinutes(-1), now.AddMinutes(-1), null, null, 0),
            new(second, "co 5 min", now.AddMinutes(-3), now.AddHours(-2.5), "Logowanie odrzucone: Logowanie nie powiodło się.", now.AddHours(-2), 2),
        };

        return new ReportData(
            day, start, now, timeZone, [first, second], actions, statuses,
            [new RuleProblem("bad", "Stara reguła", "Reguła „Stara reguła”: nieznana definicja „subject-is”.")],
            ActiveRules: 6, TestRules: 1,
            new AgentInfo(AppInfo.Version, "rasp3", now.AddDays(-3), DryRun: false));

        static ActionRecord Moved(DateTimeOffset at, string account, string rule, string sender, string subject) =>
            new(at, account, ActionKind.Moved, rule, rule, sender, subject, at);
    }
}
