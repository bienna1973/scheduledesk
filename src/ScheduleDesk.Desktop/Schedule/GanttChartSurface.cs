using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Desktop.Schedule;

public sealed class GanttTaskInvokedEventArgs(TaskId taskId) : EventArgs
{
    public TaskId TaskId { get; } = taskId;
}

/// <summary>Native WPF drawing surface for the current visible schedule rows.</summary>
public sealed partial class GanttChartSurface : FrameworkElement
{
    public const double AxisHeight = 36;
    public const double RowHeight = 46;
    public static readonly DependencyProperty ShowAxisProperty = DependencyProperty.Register(
        nameof(ShowAxis), typeof(bool), typeof(GanttChartSurface), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AxisOnlyProperty = DependencyProperty.Register(
        nameof(AxisOnly), typeof(bool), typeof(GanttChartSurface), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(ObservableCollection<ScheduleTaskRowViewModel>), typeof(GanttChartSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnRowsChanged));
    public static readonly DependencyProperty RangeRowsProperty = DependencyProperty.Register(
        nameof(RangeRows), typeof(IReadOnlyList<ScheduleTaskRowViewModel>), typeof(GanttChartSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnRelationshipLayoutChanged));
    public static readonly DependencyProperty DataDateProperty = DependencyProperty.Register(
        nameof(DataDate), typeof(DateOnly), typeof(GanttChartSurface),
        new FrameworkPropertyMetadata(new DateOnly(2026, 10, 19), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PixelsPerDayProperty = DependencyProperty.Register(
        nameof(PixelsPerDay), typeof(double), typeof(GanttChartSurface),
        new FrameworkPropertyMetadata(GanttTimeScale.Default, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnRelationshipLayoutChanged, CoercePixelsPerDay));

    private ObservableCollection<ScheduleTaskRowViewModel>? observedRows;
    private readonly HashSet<ScheduleTaskRowViewModel> observedItems = [];
    private readonly ToolTip taskToolTip = new() { MaxWidth = 320, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public ObservableCollection<ScheduleTaskRowViewModel>? Rows { get => (ObservableCollection<ScheduleTaskRowViewModel>?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public IReadOnlyList<ScheduleTaskRowViewModel>? RangeRows { get => (IReadOnlyList<ScheduleTaskRowViewModel>?)GetValue(RangeRowsProperty); set => SetValue(RangeRowsProperty, value); }
    public DateOnly DataDate { get => (DateOnly)GetValue(DataDateProperty); set => SetValue(DataDateProperty, value); }
    public double PixelsPerDay { get => (double)GetValue(PixelsPerDayProperty); set => SetValue(PixelsPerDayProperty, value); }
    public GanttTimeline? Timeline => CreateTimeline();
    public bool ShowAxis { get => (bool)GetValue(ShowAxisProperty); set => SetValue(ShowAxisProperty, value); }
    public bool AxisOnly { get => (bool)GetValue(AxisOnlyProperty); set => SetValue(AxisOnlyProperty, value); }
    private double BodyTop => ShowAxis ? AxisHeight : 0;
    public event EventHandler<GanttTaskInvokedEventArgs>? TaskInvoked;

    public GanttChartSurface()
    {
        ToolTip = taskToolTip;
        ToolTipService.SetInitialShowDelay(this, 350);
        ToolTipService.SetShowDuration(this, 12000);
        ToolTipOpening += OnToolTipOpening;
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var timeline = CreateTimeline();
        if (timeline is null) return new(240, AxisHeight);
        var rowCount = Rows?.Count ?? 0;
        return new(Math.Max(1, timeline.ContentWidth), AxisOnly ? AxisHeight : BodyTop + rowCount * RowHeight);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var timeline = CreateTimeline();
        if (timeline is null) return;
        var rows = Rows ?? new ObservableCollection<ScheduleTaskRowViewModel>();
        var width = timeline.ContentWidth;
        var height = AxisOnly ? AxisHeight : BodyTop + rows.Count * RowHeight;
        drawingContext.DrawRectangle(ResourceBrush("GanttSurface", Color.FromRgb(255, 255, 255)), null, new Rect(0, 0, width, height));
        if (!AxisOnly)
        {
            var (firstRow, endRow) = VisibleRowRange(rows.Count);
            DrawRowsAndLines(drawingContext, rows, timeline, width, height, firstRow, endRow);
            DrawRelationships(drawingContext);
            DrawTasks(drawingContext, rows, timeline, firstRow, endRow);
        }
        if (ShowAxis) DrawAxis(drawingContext, timeline, width);
        DrawDataDate(drawingContext, timeline, height);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (InvokeTaskAt(e.GetPosition(this))) e.Handled = true;
    }

    public bool InvokeTaskAt(Point point)
    {
        var row = TaskAtPointer(point, out _);
        if (row is null || !PointerHitsGlyph(row, point)) return false;
        TaskInvoked?.Invoke(this, new(row.TaskId));
        return true;
    }

    public bool LocateTask(ScrollViewer viewport, ScheduleTaskRowViewModel row)
    {
        var timeline = CreateTimeline();
        if (timeline is null || viewport.ViewportWidth <= 0) return false;
        var start = timeline.XFor(row.PlannedStart);
        var end = start + timeline.WidthFor(row.PlannedStart, row.PlannedFinish);
        if (row.Task.Kind == ScheduleTaskKind.Milestone)
        {
            start = timeline.XFor(row.PlannedStart.ToDateTime(new TimeOnly(12, 0))) - 7;
            end = start + 14;
        }
        if (start >= viewport.HorizontalOffset && end <= viewport.HorizontalOffset + viewport.ViewportWidth) return false;
        var target = end - start <= viewport.ViewportWidth
            ? (start + end) / 2 - viewport.ViewportWidth / 2
            : start - Math.Min(24, viewport.ViewportWidth * .05);
        viewport.ScrollToHorizontalOffset(Math.Clamp(target, 0, viewport.ScrollableWidth));
        return true;
    }

    /// <summary>Changes the scale while keeping the date under the anchor point stationary.</summary>
    public void SetTimeScale(double pixelsPerDay) => SetCurrentValue(PixelsPerDayProperty, pixelsPerDay);

    public void SetTimeScaleAnchored(ScrollViewer viewport, double pixelsPerDay, double? anchorViewportX = null)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        var timeline = CreateTimeline();
        if (timeline is null || viewport.ViewportWidth <= 0) return;

        var anchorX = Math.Clamp(anchorViewportX ?? viewport.ViewportWidth / 2, 0, viewport.ViewportWidth);
        var anchorDate = timeline.DateTimeAtX(viewport.HorizontalOffset + anchorX);
        SetTimeScale(GanttTimeScale.Clamp(pixelsPerDay));
        viewport.UpdateLayout();

        var updated = CreateTimeline();
        if (updated is null) return;
        viewport.ScrollToHorizontalOffset(Math.Clamp(updated.XFor(anchorDate) - anchorX, 0, viewport.ScrollableWidth));
    }

    public void ZoomBy(ScrollViewer viewport, double factor, double? anchorViewportX = null)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        SetTimeScaleAnchored(viewport, PixelsPerDay * factor, anchorViewportX);
    }

    public bool ApplyWheelZoom(ScrollViewer viewport, int delta, bool controlPressed, double pointerViewportX)
    {
        if (!controlPressed || delta == 0) return false;
        ZoomBy(viewport, delta > 0 ? 1.2 : 1 / 1.2, pointerViewportX);
        return true;
    }

    /// <summary>Reserved horizontal date-jump adapter for a future toolbar or Data Date action.</summary>
    public void ScrollToDate(ScrollViewer viewport, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        var timeline = CreateTimeline();
        if (timeline is null) return;
        viewport.ScrollToHorizontalOffset(Math.Clamp(timeline.XFor(date), 0, viewport.ScrollableWidth));
    }

    public void ScrollToDataDate(ScrollViewer viewport) => ScrollToDate(viewport, DataDate);

    /// <summary>Fits the full project date range into the current Gantt viewport.</summary>
    public void FitToProjectRange(ScrollViewer viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        var timeline = CreateTimeline();
        if (timeline is null || timeline.DayCount <= 0 || viewport.ViewportWidth <= 0) return;
        SetTimeScale(GanttTimeScale.Fit(timeline.DayCount, viewport.ViewportWidth));
        viewport.UpdateLayout();
        viewport.ScrollToHorizontalOffset(0);
    }

    public static string BuildTaskToolTipText(ScheduleTaskRowViewModel row) =>
        $"{row.Name}\nWBS：{row.WbsCode}\n计划开始：{row.PlannedStart:yyyy-MM-dd}\n计划完成：{row.PlannedFinish:yyyy-MM-dd}\n计划工期：{row.PlannedDurationDays:0.#}天\n完成率：{row.PercentComplete:0.#}%";

    private GanttTimeline? CreateTimeline()
    {
        var range = RangeRows;
        if (range is { Count: > 0 }) return GanttTimeline.Create(range, PixelsPerDay);
        var rows = Rows;
        return rows is { Count: > 0 } ? GanttTimeline.Create(rows, PixelsPerDay) : null;
    }

    private (int First, int End) VisibleRowRange(int rowCount)
    {
        if (rowCount == 0) return (0, 0);
        var top = relationViewport?.Top ?? 0;
        var viewportHeight = relationViewport is { Height: > 0 } viewport ? viewport.Height : ActualHeight;
        if (viewportHeight <= 0) return (0, rowCount);
        var first = Math.Clamp((int)Math.Floor((top - BodyTop) / RowHeight), 0, rowCount);
        var end = Math.Clamp((int)Math.Ceiling((top + viewportHeight - BodyTop) / RowHeight), first, rowCount);
        return (first, Math.Min(rowCount, end + 1));
    }

    private Rect VisibleViewport(double width, double height) => relationViewport is { Width: > 0, Height: > 0 } viewport
        ? new(viewport.Left, viewport.Top, viewport.Width, viewport.Height)
        : new(0, 0, ActualWidth > 0 ? ActualWidth : width, ActualHeight > 0 ? ActualHeight : height);

    private void DrawRowsAndLines(DrawingContext dc, IReadOnlyList<ScheduleTaskRowViewModel> rows, GanttTimeline timeline, double width, double height, int firstRow, int endRow)
    {
        var linePen = new Pen(ResourceBrush("GanttGridLine", Color.FromRgb(237, 241, 243)), 1);
        var monthPen = new Pen(ResourceBrush("GanttMonthLine", Color.FromRgb(218, 226, 230)), 1);
        var viewport = VisibleViewport(width, height);
        for (var i = firstRow; i < endRow; i++)
        {
            var row = rows[i];
            var y = BodyTop + i * RowHeight;
            var fill = row.IsCurrentSelection
                ? ResourceBrush("GanttSelected", Color.FromRgb(224, 241, 241))
                : ResourceBrush(DepthResource(row.Depth), DepthFallback(row.Depth));
            dc.DrawRectangle(fill, null, new Rect(0, y, width, RowHeight));
            if (row.IsCurrentSelection)
                dc.DrawRectangle(ResourceBrush("Accent", Color.FromRgb(18, 153, 156)), null, new Rect(0, y, 3, RowHeight));
            dc.DrawLine(linePen, new Point(0, y + RowHeight), new Point(width, y + RowHeight));
        }

        foreach (var date in GridTicks(timeline))
        {
            var x = timeline.XFor(date);
            if (x < viewport.Left || x > viewport.Right || x < 0 || x > width) continue;
            dc.DrawLine(linePen, new Point(x, BodyTop), new Point(x, height));
        }
        foreach (var date in MajorTicks(timeline))
        {
            var x = timeline.XFor(date);
            if (x < viewport.Left || x > viewport.Right || x < 0 || x > width) continue;
            dc.DrawLine(monthPen, new Point(x, 0), new Point(x, height));
        }
    }

    private void DrawTasks(DrawingContext dc, IReadOnlyList<ScheduleTaskRowViewModel> rows, GanttTimeline timeline, int firstRow, int endRow)
    {
        for (var index = firstRow; index < endRow; index++)
        {
            var row = rows[index];
            var glyph = ScheduleGanttProjection.GlyphFor(row.Task.Kind);
            if (glyph == GanttRowGlyph.None) continue;
            var startX = timeline.XFor(row.PlannedStart);
            var barWidth = timeline.WidthFor(row.PlannedStart, row.PlannedFinish);
            var y = BodyTop + index * RowHeight;
            var (surface, fill) = StatusBrushes(row.Status);
            switch (glyph)
            {
                case GanttRowGlyph.SummaryBracket:
                {
                    var summaryFill = row.Status == ScheduleTaskStatus.InProgress
                        ? ResourceBrush("GanttSummary", Color.FromRgb(82, 108, 125)) : fill;
                    var pen = new Pen(summaryFill, 2);
                    var baseY = y + 21;
                    dc.DrawLine(pen, new Point(startX, baseY), new Point(startX + barWidth, baseY));
                    dc.DrawLine(pen, new Point(startX, baseY), new Point(startX, baseY + 7));
                    dc.DrawLine(pen, new Point(startX + barWidth, baseY), new Point(startX + barWidth, baseY + 7));
                    break;
                }
                case GanttRowGlyph.ActivityBar:
                {
                    var rect = new Rect(startX, y + 15, Math.Max(4, barWidth), 17);
                    dc.DrawRoundedRectangle(surface, null, rect, 2, 2);
                    var progress = Math.Clamp(row.PercentComplete, 0, 100) / 100d;
                    if (progress > 0)
                        dc.DrawRoundedRectangle(fill, null, new Rect(rect.X, rect.Y, Math.Max(0, rect.Width * progress), rect.Height), 2, 2);
                    break;
                }
                case GanttRowGlyph.MilestoneDiamond:
                {
                    var center = new Point(timeline.XFor(row.PlannedStart.ToDateTime(new TimeOnly(12, 0))), y + RowHeight / 2);
                    var diamond = new StreamGeometry();
                    using (var context = diamond.Open())
                    {
                        context.BeginFigure(new(center.X, center.Y - 7), true, true);
                        context.LineTo(new(center.X + 7, center.Y), true, false);
                        context.LineTo(new(center.X, center.Y + 7), true, false);
                        context.LineTo(new(center.X - 7, center.Y), true, false);
                    }
                    if (diamond.CanFreeze) diamond.Freeze();
                    dc.DrawGeometry(fill, new Pen(Brushes.White, 1), diamond);
                    break;
                }
            }
        }
    }

    private void DrawAxis(DrawingContext dc, GanttTimeline timeline, double width)
    {
        var monthSurface = ResourceBrush("GanttAxisMonth", Color.FromRgb(241, 245, 246));
        var weekSurface = ResourceBrush("GanttAxisWeek", Color.FromRgb(248, 250, 251));
        var line = new Pen(ResourceBrush("GanttMonthLine", Color.FromRgb(218, 226, 230)), 1);
        var viewport = VisibleViewport(width, AxisHeight);
        dc.DrawRectangle(monthSurface, null, new Rect(0, 0, width, AxisHeight / 2));
        dc.DrawRectangle(weekSurface, null, new Rect(0, AxisHeight / 2, width, AxisHeight / 2));

        var majorTicks = MajorTicks(timeline);
        if (PixelsPerDay < 1.3)
        {
            for (var i = 0; i < majorTicks.Count; i++)
            {
                var x = timeline.XFor(majorTicks[i]);
                var next = i + 1 < majorTicks.Count ? timeline.XFor(majorTicks[i + 1]) : width;
                if (next < viewport.Left || x > viewport.Right) continue;
                if (next - x < 36) continue;
                var quarter = (majorTicks[i].Month - 1) / 3 + 1;
                DrawText(dc, $"{majorTicks[i].Year} Q{quarter}", x + 3, 2, 8, ResourceBrush("Ink", Color.FromRgb(18, 35, 51)));
            }
        }
        else if (PixelsPerDay < 4.5)
        {
            for (var i = 0; i < majorTicks.Count; i++)
            {
                var date = majorTicks[i];
                var next = i + 1 < majorTicks.Count ? timeline.XFor(majorTicks[i + 1]) : width;
                if (next < viewport.Left || timeline.XFor(date) > viewport.Right) continue;
                DrawMonthLabel(dc, date, timeline.XFor(date), next, 9);
            }
        }
        else
        {
            for (var i = 0; i < majorTicks.Count; i++)
            {
                var date = majorTicks[i];
                var x = timeline.XFor(date);
                var next = i + 1 < majorTicks.Count ? timeline.XFor(majorTicks[i + 1]) : width;
                if (next < viewport.Left || x > viewport.Right || x < 0 || x > width) continue;
                DrawMonthLabel(dc, date, x, next, 2);
                if (PixelsPerDay >= 14)
                {
                    var firstDay = Math.Max(0, date.DayNumber - timeline.StartDate.DayNumber);
                    var endDay = i + 1 < majorTicks.Count ? Math.Min(timeline.DayCount, majorTicks[i + 1].DayNumber - timeline.StartDate.DayNumber) : timeline.DayCount;
                    for (var dayIndex = firstDay; dayIndex < endDay; dayIndex++)
                    {
                        var day = timeline.StartDate.AddDays(dayIndex);
                        var dayX = timeline.XFor(day);
                        if (dayX < viewport.Left || dayX > viewport.Right) continue;
                        DrawText(dc, day.ToString("d", CultureInfo.InvariantCulture), dayX + 3, AxisHeight / 2 + 3, 7, ResourceBrush("Muted", Color.FromRgb(97, 120, 139)));
                    }
                }
                else
                {
                    var firstWeek = Math.Max(0, (date.DayNumber - timeline.StartDate.DayNumber) / 7);
                    var endWeek = i + 1 < majorTicks.Count ? Math.Min((timeline.DayCount + 6) / 7, (majorTicks[i + 1].DayNumber - timeline.StartDate.DayNumber + 6) / 7) : (timeline.DayCount + 6) / 7;
                    for (var j = firstWeek; j < endWeek; j++)
                    {
                        var weekDate = timeline.StartDate.AddDays(j * 7);
                        var weekX = timeline.XFor(weekDate);
                        if (weekX < x || weekX >= next || weekX < viewport.Left || weekX > viewport.Right || (PixelsPerDay < 7 && j % 2 != 0)) continue;
                        DrawText(dc, weekDate.ToString("MM/dd", CultureInfo.InvariantCulture), weekX + 2, AxisHeight / 2 + 3, 8, ResourceBrush("Muted", Color.FromRgb(97, 120, 139)));
                    }
                }
            }
        }
        dc.DrawLine(line, new Point(0, AxisHeight / 2), new Point(width, AxisHeight / 2));
        dc.DrawLine(line, new Point(0, AxisHeight), new Point(width, AxisHeight));
    }

    private void DrawDataDate(DrawingContext dc, GanttTimeline timeline, double height)
    {
        if (DataDate < timeline.StartDate || DataDate >= timeline.EndDateExclusive) return;
        var x = timeline.XFor(DataDate.ToDateTime(new TimeOnly(12, 0)));
        var pen = new Pen(ResourceBrush("Accent", Color.FromRgb(18, 153, 156)), 1.5) { DashStyle = DashStyles.Dash };
        dc.DrawLine(pen, new Point(x, 0), new Point(x, height));
    }

    private void DrawMonthLabel(DrawingContext dc, DateOnly date, double x, double next, double y)
    {
        var width = next - x;
        if (width < 30) return;
        var label = width >= 62 ? date.ToString("yyyy年M月", CultureInfo.GetCultureInfo("zh-CN")) : date.ToString("yy/MM", CultureInfo.InvariantCulture);
        DrawText(dc, label, x + 3, y, 8, ResourceBrush("Ink", Color.FromRgb(18, 35, 51)));
    }

    private void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush)
    {
        var formatted = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
            new Typeface("Segoe UI, Microsoft YaHei UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted, new Point(x, y));
    }

    private (Brush Surface, Brush Fill) StatusBrushes(ScheduleTaskStatus status) => status switch
    {
        ScheduleTaskStatus.Complete => (ResourceBrush("GanttCompleteSurface", Color.FromRgb(225, 239, 234)), ResourceBrush("GanttComplete", Color.FromRgb(53, 130, 113))),
        ScheduleTaskStatus.InProgress => (ResourceBrush("GanttProgressSurface", Color.FromRgb(220, 232, 238)), ResourceBrush("GanttProgress", Color.FromRgb(57, 116, 138))),
        ScheduleTaskStatus.AtRisk => (ResourceBrush("GanttRiskSurface", Color.FromRgb(248, 229, 226)), ResourceBrush("GanttRisk", Color.FromRgb(196, 98, 94))),
        _ => (ResourceBrush("GanttNotStartedSurface", Color.FromRgb(232, 236, 239)), ResourceBrush("GanttNotStarted", Color.FromRgb(139, 152, 162)))
    };

    private Brush ResourceBrush(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
    private static string DepthResource(int depth) => depth switch { 0 => "WbsDepth0", 1 => "WbsDepth1", 2 => "WbsDepth2", _ => "GanttSurface" };
    private static Color DepthFallback(int depth) => depth switch
    {
        0 => Color.FromRgb(232, 238, 241), 1 => Color.FromRgb(240, 243, 245), 2 => Color.FromRgb(247, 248, 249), _ => Colors.White
    };

    private void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var text = ToolTipTextAt(Mouse.GetPosition(this));
        if (text is null) { e.Handled = true; return; }
        taskToolTip.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(6) };
    }

    private ScheduleTaskRowViewModel? TaskAtPointer(Point point, out GanttTimeline? timeline)
    {
        timeline = CreateTimeline();
        if (timeline is null || AxisOnly || point.Y < BodyTop || Rows is null) return null;
        var index = (int)((point.Y - BodyTop) / RowHeight);
        return index >= 0 && index < Rows.Count ? Rows[index] : null;
    }

    private bool PointerHitsGlyph(ScheduleTaskRowViewModel row, Point point)
    {
        var timeline = CreateTimeline();
        if (timeline is null) return false;
        var x = timeline.XFor(row.PlannedStart);
        var width = timeline.WidthFor(row.PlannedStart, row.PlannedFinish);
        var rowY = BodyTop + (Rows?.IndexOf(row) ?? -1) * RowHeight;
        return ScheduleGanttProjection.GlyphFor(row.Task.Kind) switch
        {
            GanttRowGlyph.ActivityBar => point.X >= x && point.X <= x + Math.Max(4, width) && point.Y >= rowY + 15 && point.Y <= rowY + 32,
            GanttRowGlyph.SummaryBracket => point.X >= x - 2 && point.X <= x + width + 2 && point.Y >= rowY + 15 && point.Y <= rowY + 32,
            GanttRowGlyph.MilestoneDiamond => Math.Abs(point.X - timeline.XFor(row.PlannedStart.ToDateTime(new TimeOnly(12, 0)))) <= 9 && Math.Abs(point.Y - (rowY + RowHeight / 2)) <= 9,
            _ => false
        };
    }

    private static object CoercePixelsPerDay(DependencyObject dependencyObject, object baseValue) =>
        GanttTimeScale.Clamp((double)baseValue);

    private IReadOnlyList<DateOnly> GridTicks(GanttTimeline timeline) => PixelsPerDay switch
    {
        _ when GanttTimeScale.TickUnit(PixelsPerDay) == GanttTickUnit.Day => timeline.DayTicks(),
        _ when GanttTimeScale.TickUnit(PixelsPerDay) == GanttTickUnit.Week => timeline.WeekTicks(),
        _ when GanttTimeScale.TickUnit(PixelsPerDay) == GanttTickUnit.Month => timeline.MonthTicks(),
        _ => timeline.QuarterTicks()
    };

    private IReadOnlyList<DateOnly> MajorTicks(GanttTimeline timeline) =>
        PixelsPerDay < 1.3 ? timeline.QuarterTicks() : timeline.MonthTicks();

    private static void OnRowsChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var chart = (GanttChartSurface)dependencyObject;
        chart.ObserveRows(e.NewValue as ObservableCollection<ScheduleTaskRowViewModel>);
        chart.InvalidateRelationshipPlan();
        chart.InvalidateMeasure();
        chart.InvalidateVisual();
    }

    private void ObserveRows(ObservableCollection<ScheduleTaskRowViewModel>? rows)
    {
        if (observedRows is not null) observedRows.CollectionChanged -= OnRowsCollectionChanged;
        foreach (var row in observedItems) row.PropertyChanged -= OnRowPropertyChanged;
        observedItems.Clear();
        observedRows = rows;
        if (observedRows is null) return;
        observedRows.CollectionChanged += OnRowsCollectionChanged;
        foreach (var row in observedRows) AddObservedRow(row);
    }

    private void OnRowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateRelationshipPlan();
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var row in observedItems) row.PropertyChanged -= OnRowPropertyChanged;
            observedItems.Clear();
            if (observedRows is not null) foreach (var row in observedRows) AddObservedRow(row);
        }
        else
        {
            if (e.OldItems is not null) foreach (ScheduleTaskRowViewModel row in e.OldItems) RemoveObservedRow(row);
            if (e.NewItems is not null) foreach (ScheduleTaskRowViewModel row in e.NewItems) AddObservedRow(row);
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void AddObservedRow(ScheduleTaskRowViewModel row)
    {
        if (observedItems.Add(row)) row.PropertyChanged += OnRowPropertyChanged;
    }

    private void RemoveObservedRow(ScheduleTaskRowViewModel row)
    {
        if (observedItems.Remove(row)) row.PropertyChanged -= OnRowPropertyChanged;
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScheduleTaskRowViewModel.IsCurrentSelection)) InvalidateVisual();
    }
}
