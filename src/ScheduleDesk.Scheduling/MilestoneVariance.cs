namespace ScheduleDesk.Scheduling;

internal static class MilestoneVariance
{
    public static DateVariance Compare(string basis, DateTimeOffset? target, DateTimeOffset forecast,
        P2BCalendarProfile calendar, int secondsPerWorkingDay)
    {
        string method = calendar.ResolvedWorkIntervals is null ? "RecurringCalendar" : "ResolvedIntervals";
        if (!target.HasValue) return new(basis, null, "NotSupplied", null, null, null, method);
        var date = target.Value.ToOffset(forecast.Offset);
        int days = (forecast.Date - date.Date).Days;
        var start = forecast < date ? forecast : date;
        var end = forecast < date ? date : forecast;
        string state = forecast > date ? "Late" : forecast < date ? "Early" : "OnTime";
        long? ticks = WorkTicks(start, end, calendar);
        decimal? workingDays = ticks.HasValue ? (decimal)ticks.Value / TimeSpan.TicksPerSecond / secondsPerWorkingDay : null;
        // F1 works at whole-second precision. Keep subsecond target variance in the day equivalent.
        long? seconds = ticks / TimeSpan.TicksPerSecond;
        if (state == "Early") { seconds = -seconds; workingDays = -workingDays; }
        return new(basis, date, state, days, seconds, workingDays, ticks.HasValue ? method : "OutsideCoverage");
    }

    private static long? WorkTicks(DateTimeOffset start, DateTimeOffset end, P2BCalendarProfile calendar)
    {
        if (start == end) return 0;
        long Overlap(long left, long right) => Math.Max(0, Math.Min(right, end.UtcTicks) - Math.Max(left, start.UtcTicks));
        long total = 0;
        if (calendar.ResolvedWorkIntervals is { } intervals)
        {
            long UtcTicks(long epoch) => DateTimeOffset.FromUnixTimeSeconds(epoch).UtcTicks;
            if (start.UtcTicks < UtcTicks(intervals[0].StartUtcEpochSeconds) || end.UtcTicks > UtcTicks(intervals[^1].EndUtcEpochSeconds)) return null;
            foreach (var interval in intervals) total += Overlap(UtcTicks(interval.StartUtcEpochSeconds), UtcTicks(interval.EndUtcEpochSeconds));
            return total;
        }
        if (calendar.Is7Day && calendar.IsContinuous24h) return (end - start).Ticks;
        if ((end.Date - start.Date).Days > 3660) return null;
        for (var day = new DateTimeOffset(start.Date, start.Offset); day < end; day = day.AddDays(1))
        {
            if (!calendar.Is7Day && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            total += calendar.IsContinuous24h ? Overlap(day.UtcTicks, day.AddDays(1).UtcTicks) :
                Overlap(day.AddHours(8).UtcTicks, day.AddHours(12).UtcTicks) + Overlap(day.AddHours(13).UtcTicks, day.AddHours(17).UtcTicks);
        }
        return total;
    }
}
