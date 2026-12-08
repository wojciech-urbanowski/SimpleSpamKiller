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

    /// <summary>Chwila pory raportu danego dnia (w strefie raportu; przy zmianie czasu – według reguł strefy).</summary>
    public static DateTimeOffset ReportInstant(DateOnly day, TimeOnly time, TimeZoneInfo timeZone)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(local))
            local = local.AddHours(1); // pora w „przeskoczonej” godzinie wiosną – godzinę później
        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }
}
