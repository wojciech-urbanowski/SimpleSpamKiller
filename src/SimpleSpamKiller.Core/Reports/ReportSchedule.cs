namespace SimpleSpamKiller.Core.Reports;

/// <summary>Pora raportu dziennego w strefie z konfiguracji.</summary>
public static class ReportSchedule
{
    /// <summary>
    /// Dzień ostatniej pory raportu, która już minęła: dziś, gdy pora dziś już była, inaczej wczoraj. Raport dla tego dnia
    /// jest należny, dopóki nie został wysłany – tak agent wyłączony o porze raportu nadrabia go po starcie.
    /// </summary>
    public static DateOnly LatestDueDay(DateTimeOffset now, TimeOnly time, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(now, timeZone);
        var today = DateOnly.FromDateTime(local.DateTime);
        return TimeOnly.FromDateTime(local.DateTime) >= time ? today : today.AddDays(-1);
    }
}
