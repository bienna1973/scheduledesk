using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public enum GanttRowGlyph { None, ActivityBar, SummaryBracket, MilestoneDiamond }
public enum GanttTimePreset { Day, Week, Month, Quarter }
public enum GanttTickUnit { Day, Week, Month, Quarter }

public static class GanttTimeScale
{
    public const double Minimum = 0.5;
    public const double Maximum = 24;
    public const double Default = 5;

    public static double For(GanttTimePreset preset) => preset switch
    {
        GanttTimePreset.Day => 20,
        GanttTimePreset.Week => 5,
        GanttTimePreset.Month => 2.5,
        GanttTimePreset.Quarter => 0.75,
        _ => Default
    };

    public static double Clamp(double pixelsPerDay) =>
        double.IsFinite(pixelsPerDay) ? Math.Clamp(pixelsPerDay, Minimum, Maximum) : Default;

    public static GanttTickUnit TickUnit(double pixelsPerDay) => pixelsPerDay switch
    {
        >= 14 => GanttTickUnit.Day,
        >= 4.5 => GanttTickUnit.Week,
        >= 1.3 => GanttTickUnit.Month,
        _ => GanttTickUnit.Quarter
    };

    public static double Fit(int dayCount, double viewportWidth, double horizontalPadding = 24)
    {
        if (dayCount <= 0 || !double.IsFinite(viewportWidth) || viewportWidth <= 0) return Default;
        return Clamp((viewportWidth - Math.Max(0, horizontalPadding)) / dayCount);
    }
}

/// <summary>Presentation placement retains the source row and TaskId; its index is only a drawing coordinate.</summary>
public sealed record GanttRowPlacement(int VisibleIndex, ScheduleTaskRowViewModel Source)
{
    public TaskId TaskId => Source.TaskId;
    public GanttRowGlyph Glyph => ScheduleGanttProjection.GlyphFor(Source.Task.Kind);
}

public static class ScheduleGanttProjection
{
    public static IReadOnlyList<GanttRowPlacement> BuildRows(IEnumerable<ScheduleTaskRowViewModel> visibleRows)
    {
        var result = visibleRows.Select((row, index) => new GanttRowPlacement(index, row)).ToArray();
        if (result.Select(row => row.TaskId).Distinct().Count() != result.Length)
            throw new InvalidOperationException("Visible Gantt rows contain duplicate TaskId values.");
        return result;
    }

    public static GanttRowGlyph GlyphFor(ScheduleTaskKind kind) => kind switch
    {
        ScheduleTaskKind.CpmActivity => GanttRowGlyph.ActivityBar,
        ScheduleTaskKind.Summary => GanttRowGlyph.SummaryBracket,
        ScheduleTaskKind.Milestone => GanttRowGlyph.MilestoneDiamond,
        _ => GanttRowGlyph.None
    };
}

/// <summary>Calendar scale derived from the complete project task range, so filtering never moves existing bars.</summary>
public sealed record GanttTimeline(DateOnly StartDate, DateOnly EndDateExclusive, double PixelsPerDay)
{
    public int DayCount => EndDateExclusive.DayNumber - StartDate.DayNumber;
    public double ContentWidth => DayCount * PixelsPerDay;

    public static GanttTimeline Create(IEnumerable<ScheduleTaskRowViewModel> allRows, double pixelsPerDay = 5)
    {
        pixelsPerDay = GanttTimeScale.Clamp(pixelsPerDay);
        var rows = allRows.ToArray();
        if (rows.Length == 0) throw new ArgumentException("A Gantt timeline requires at least one project task.", nameof(allRows));

        var first = rows.Min(row => row.PlannedStart);
        var last = rows.Max(row => row.PlannedFinish);
        var daysFromMonday = ((int)first.DayOfWeek + 6) % 7;
        var start = first.AddDays(-daysFromMonday);
        var endExclusive = last.AddDays(1);
        var daysToMonday = ((int)DayOfWeek.Monday - (int)endExclusive.DayOfWeek + 7) % 7;
        endExclusive = endExclusive.AddDays(daysToMonday);
        return new(start, endExclusive, pixelsPerDay);
    }

    public double XFor(DateOnly date) => XFor(date.ToDateTime(TimeOnly.MinValue));

    public double XFor(DateTime dateTime) => (dateTime - StartDate.ToDateTime(TimeOnly.MinValue)).TotalDays * PixelsPerDay;

    public DateTime DateTimeAtX(double x)
    {
        var start = StartDate.ToDateTime(TimeOnly.MinValue);
        var end = EndDateExclusive.ToDateTime(TimeOnly.MinValue);
        return start.AddDays(Math.Clamp(x / PixelsPerDay, 0, (end - start).TotalDays));
    }

    public double WidthFor(DateOnly start, DateOnly finish) =>
        Math.Max(PixelsPerDay, XFor(finish.AddDays(1)) - XFor(start));

    public IReadOnlyList<DateOnly> MonthTicks()
    {
        var ticks = new List<DateOnly> { StartDate };
        var date = new DateOnly(StartDate.Year, StartDate.Month, 1).AddMonths(1);
        while (date < EndDateExclusive) { ticks.Add(date); date = date.AddMonths(1); }
        return ticks;
    }

    public IReadOnlyList<DateOnly> WeekTicks()
    {
        var ticks = new List<DateOnly>();
        for (var date = StartDate; date < EndDateExclusive; date = date.AddDays(7)) ticks.Add(date);
        return ticks;
    }

    public IReadOnlyList<DateOnly> DayTicks()
    {
        var ticks = new List<DateOnly>(DayCount);
        for (var date = StartDate; date < EndDateExclusive; date = date.AddDays(1)) ticks.Add(date);
        return ticks;
    }

    public IReadOnlyList<DateOnly> QuarterTicks()
    {
        var ticks = new List<DateOnly> { StartDate };
        var month = ((StartDate.Month - 1) / 3 + 1) * 3 + 1;
        var year = StartDate.Year;
        if (month > 12) { month = 1; year++; }
        var date = new DateOnly(year, month, 1);
        while (date < EndDateExclusive) { ticks.Add(date); date = date.AddMonths(3); }
        return ticks;
    }
}
