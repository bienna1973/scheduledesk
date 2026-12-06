using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;

namespace ScheduleDesk.Desktop.Forecast;

/// <summary>Native WPF date comparison surface shared with the milestone table selection.</summary>
public sealed class MilestoneDateChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(ObservableCollection<MilestoneComparisonViewModel>), typeof(MilestoneDateChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PixelsPerDayProperty = DependencyProperty.Register(nameof(PixelsPerDay), typeof(double), typeof(MilestoneDateChart), new FrameworkPropertyMetadata(2.4, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedMilestoneProperty = DependencyProperty.Register(nameof(SelectedMilestone), typeof(MilestoneComparisonViewModel), typeof(MilestoneDateChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    private const double Left = 170, Right = 24, AxisHeight = 38, RowHeight = 48;
    public ObservableCollection<MilestoneComparisonViewModel>? ItemsSource { get => (ObservableCollection<MilestoneComparisonViewModel>?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public double PixelsPerDay { get => (double)GetValue(PixelsPerDayProperty); set => SetValue(PixelsPerDayProperty, value); }
    public MilestoneComparisonViewModel? SelectedMilestone { get => (MilestoneComparisonViewModel?)GetValue(SelectedMilestoneProperty); set => SetValue(SelectedMilestoneProperty, value); }
    public double DateToX(DateOnly date)
    {
        var dates = ItemsSource?.SelectMany(AllDates).ToArray() ?? [];
        if (dates.Length == 0) return Left;
        var first = dates.Min().AddDays(-14);
        return Left + (date.DayNumber - first.DayNumber) * PixelsPerDay;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = ItemsSource?.Count ?? 0;
        return new(Math.Max(Left + Right + 500, availableSize.Width), AxisHeight + count * RowHeight + 8);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var rows = ItemsSource;
        if (rows is null || rows.Count == 0) return;
        var dates = rows.SelectMany(AllDates).ToArray();
        if (dates.Length == 0) return;
        var first = dates.Min().AddDays(-14); var last = dates.Max().AddDays(14);
        var span = Math.Max(1, last.DayNumber - first.DayNumber);
        var naturalWidth = Left + Right + span * PixelsPerDay;
        var width = Math.Max(ActualWidth, naturalWidth);
        var height = AxisHeight + rows.Count * RowHeight;
        dc.DrawRectangle(Brush("Ux13Paper", Colors.White), null, new Rect(0, 0, width, height));
        dc.DrawRectangle(Brush("Ux13Mist", Color.FromRgb(227, 235, 239)), null, new Rect(0, 0, width, AxisHeight));
        double X(DateOnly d) => DateToX(d);
        var month = new DateOnly(first.Year, first.Month, 1);
        while (month <= last)
        {
            var x = X(month);
            dc.DrawLine(Pen("Ux13Line", Color.FromRgb(220, 228, 233), 1), new(x, AxisHeight), new(x, height));
            DrawText(dc, month.Month == 1 || month == new DateOnly(first.Year, first.Month, 1) ? month.ToString("yyyy年MM月") : month.ToString("MM月"), 10, Brush("Ux13Ink", Color.FromRgb(16, 39, 54)), x + 4, 10, 72);
            month = month.AddMonths(1);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var item = rows[i]; var top = AxisHeight + i * RowHeight;
            if (item.IsSelected) dc.DrawRectangle(Brush("GanttSelected", Color.FromRgb(224, 241, 241)), null, new Rect(0, top, width, RowHeight));
            dc.DrawLine(Pen("Ux13Line", Color.FromRgb(220, 228, 233), 1), new(0, top + RowHeight), new(width, top + RowHeight));
            DrawText(dc, item.WbsCode + "  " + item.Name, 12, Brush("Ux13Ink", Color.FromRgb(16, 39, 54)), 12, top + 15, Left - 20);
            var center = top + RowHeight / 2;
            // Connect only the complete control/F1/F2 date sequence; markers remain on a separate lane.
            if (item.ControlDate is { } c && item.F1Date is { } f && item.F2Date is { } f2)
            {
                var connector = new Pen(Brush("Ux13DetailMuted", Color.FromRgb(126, 143, 152)), 1) { DashStyle = DashStyles.Dot };
                dc.DrawLine(connector, new(X(c), center - 11), new(X(f), center - 11));
                dc.DrawLine(connector, new(X(f), center - 11), new(X(f2), center - 11));
                DrawText(dc, $"F1→F2 {f.DayNumber - f2.DayNumber:+#;-#;0}日", 9, Brush("Ux13DetailMuted", Color.FromRgb(91, 108, 117)), Math.Min(X(f), X(f2)) + 3, center - 23, 100);
            }
            if (item.ContractDate is { } contract) Marker(dc, X(contract), center, MarkerKind.Contract, Brush("Ux13Amber", Color.FromRgb(218, 145, 76)), item.IsSelected);
            if (item.ControlDate is { } control) Marker(dc, X(control), center, MarkerKind.Control, Brush("ChartPlan", Color.FromRgb(34, 101, 139)), item.IsSelected);
            if (item.F1Date is { } f1) Marker(dc, X(f1), center, MarkerKind.F1, Brush("Scenario", Color.FromRgb(101, 88, 189)), item.IsSelected);
            if (item.F2Date is { } f2Marker) Marker(dc, X(f2Marker), center, MarkerKind.F2, Brush("Ux13Teal", Color.FromRgb(11, 141, 152)), item.IsSelected);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var index = (int)((e.GetPosition(this).Y - AxisHeight) / RowHeight);
        if (index < 0 || ItemsSource is null || index >= ItemsSource.Count) return;
        InvokeMilestoneAt(index); Focus(); e.Handled = true;
    }

    public bool InvokeMilestoneAt(int index)
    {
        if (ItemsSource is null || index < 0 || index >= ItemsSource.Count) return false;
        SelectedMilestone = ItemsSource[index]; return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = (int)((e.GetPosition(this).Y - AxisHeight) / RowHeight);
        if (ItemsSource is null || index < 0 || index >= ItemsSource.Count) { ToolTip = null; return; }
        var item = ItemsSource[index];
        ToolTip = $"{item.WbsCode} · {item.Name}\n合同节点：{item.ContractLabel}\n控制计划：{item.ControlLabel}\nF1模拟：{item.F1Label}\n当前F2模拟：{item.F2Label}\nF2相对F1改善（正数=追回）：{item.ImprovementLabel}\n偏差均按自然日；来源：{item.Source}；可信度：{item.Confidence}";
    }

    private static IEnumerable<DateOnly> AllDates(MilestoneComparisonViewModel m) { if (m.ContractDate is { } c) yield return c; if (m.ControlDate is { } p) yield return p; if (m.F1Date is { } f1) yield return f1; if (m.F2Date is { } f2) yield return f2; }
    private static void Marker(DrawingContext dc, double x, double y, MarkerKind kind, Brush brush, bool selected)
    {
        var radius = selected ? 7.5 : 6.0;
        var pen = new Pen(Brush("Ux13Paper", Colors.White), selected ? 2 : 1.5);
        switch (kind)
        {
            case MarkerKind.Contract: dc.DrawEllipse(Brush("Ux13Paper", Colors.White), new Pen(brush, selected ? 2.5 : 2), new Point(x, y), radius, radius); break;
            case MarkerKind.Control: dc.DrawRectangle(brush, pen, new(x - radius + 1, y - radius + 1, radius * 2 - 2, radius * 2 - 2)); break;
            case MarkerKind.F1: dc.DrawEllipse(brush, pen, new Point(x, y), radius, radius); break;
            case MarkerKind.F2:
                var r = radius + 1; var geometry = new StreamGeometry(); using (var c = geometry.Open()) { c.BeginFigure(new(x, y - r), true, true); c.LineTo(new(x + r, y), true, false); c.LineTo(new(x, y + r), true, false); c.LineTo(new(x - r, y), true, false); }
                geometry.Freeze(); dc.DrawGeometry(brush, pen, geometry); break;
        }
    }
    private static void DrawText(DrawingContext dc, string text, double size, Brush brush, double x, double y, double maxWidth)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI, Microsoft YaHei UI"), size, brush, 1.0) { MaxTextWidth = Math.Max(1, maxWidth), Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(formatted, new(x, y));
    }
    private static Brush Brush(string key, Color fallback) => System.Windows.Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
    private static Pen Pen(string key, Color fallback, double width) => new(Brush(key, fallback), width);
    private enum MarkerKind { Contract, Control, F1, F2 }
}
