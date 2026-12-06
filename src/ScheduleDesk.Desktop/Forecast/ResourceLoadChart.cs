using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;

namespace ScheduleDesk.Desktop.Forecast;

/// <summary>Native WPF comparison of each resource demand against its explicitly simulated capability.</summary>
public sealed class ResourceLoadChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(ObservableCollection<ForecastResourceLoadViewModel>), typeof(ResourceLoadChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedResourceProperty = DependencyProperty.Register(
        nameof(SelectedResource), typeof(ForecastResourceLoadViewModel), typeof(ResourceLoadChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    private const double HeaderHeight = 48, RowHeight = 78, Left = 280, Right = 24;
    public ObservableCollection<ForecastResourceLoadViewModel>? ItemsSource
    {
        get => (ObservableCollection<ForecastResourceLoadViewModel>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }
    public ForecastResourceLoadViewModel? SelectedResource
    {
        get => (ForecastResourceLoadViewModel?)GetValue(SelectedResourceProperty);
        set => SetValue(SelectedResourceProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Max(760, availableSize.Width), HeaderHeight + (ItemsSource?.Count ?? 0) * RowHeight + 4);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var rows = ItemsSource;
        if (rows is null || rows.Count == 0)
        {
            Text(dc, "当前方案暂无资源负荷数据", 12, Ink(), 16, 12, Math.Max(1, ActualWidth - 32));
            return;
        }
        var width = Math.Max(ActualWidth, 760);
        var plotWidth = Math.Max(240, width - Left - Right);
        var height = HeaderHeight + rows.Count * RowHeight;
        dc.DrawRectangle(Brush("Ux13Paper", Colors.White), null, new Rect(0, 0, width, height));
        dc.DrawRectangle(Brush("Ux13Mist", Color.FromRgb(230, 237, 240)), null, new Rect(0, 0, width, HeaderHeight));
        var firstDay = rows.Min(item => item.StartDate);
        var lastDay = rows.Max(item => item.EndDate);
        var dayCount = Math.Max(1, lastDay.DayNumber - firstDay.DayNumber + 1);
        var pixelsPerDay = plotWidth / dayCount;
        Text(dc, "资源负荷时间分布 · 每行按日期区间绘制；青色=需求，蓝色=模拟能力，红色=需求超过模拟能力", 10, Ink(), Left, 4, plotWidth);
        for (var day = 0; day <= dayCount; day += 7)
        {
            var x = Left + day * pixelsPerDay;
            dc.DrawLine(new Pen(Brush("Ux13Line", Color.FromRgb(220, 228, 233)), 1),
                new Point(x, HeaderHeight - 5), new Point(x, height));
            var date = firstDay.AddDays(day);
            Text(dc, date.ToString("MM-dd"), 9, Muted(), x + 3, 27, 48);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var item = rows[i];
            var top = HeaderHeight + i * RowHeight;
            if (item == SelectedResource)
                dc.DrawRectangle(Brush("GanttSelected", Color.FromRgb(224, 241, 241)), null, new Rect(0, top, width, RowHeight));
            dc.DrawLine(new Pen(Brush("Ux13Line", Color.FromRgb(220, 228, 233)), 1),
                new Point(0, top + RowHeight), new Point(width, top + RowHeight));
            Text(dc, item.ResourceName, 12, Ink(), 12, top + 13, Left - 22);
            Text(dc, item.TradeOrArea, 10, Muted(), 12, top + 34, Left - 22);
            Text(dc, item.DateRange, 9, Muted(), 12, top + 53, Left - 22);
            var intervalStart = Left + (item.StartDate.DayNumber - firstDay.DayNumber) * pixelsPerDay;
            var intervalWidth = Math.Max(8, (item.EndDate.DayNumber - item.StartDate.DayNumber + 1) * pixelsPerDay);
            var demandBrush = item.IsOverCapacity ? Brush("RiskHigh", Color.FromRgb(178, 70, 62)) :
                item.IsCapacityUnknown ? Brush("Ux13Amber", Color.FromRgb(218, 145, 76)) : Brush("Ux13Teal", Color.FromRgb(11, 141, 152));
            Text(dc, $"需求 {item.DemandLabel} {item.Unit}", 9, Ink(), intervalStart + 4, top + 7, Math.Max(1, intervalWidth - 8));
            dc.DrawRectangle(demandBrush, null, new Rect(intervalStart, top + 22, intervalWidth, 10));
            Text(dc, $"模拟能力 {item.CapabilityLabel} {item.Unit}", 9, Ink(), intervalStart + 4, top + 36, Math.Max(1, intervalWidth - 8));
            dc.DrawRectangle(Brush("ChartPlan", Color.FromRgb(34, 101, 139)), null, new Rect(intervalStart, top + 51, intervalWidth, 10));
            Text(dc, item.Capability is null ? "能力未核算" : item.IsOverCapacity ? $"缺口 {item.GapLabel}" : $"需求差额 {item.GapLabel}",
                9, item.IsOverCapacity ? Brush("RiskHigh", Color.FromRgb(150, 49, 46)) : Muted(), intervalStart + 4, top + 64, Math.Max(1, intervalWidth - 8));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var index = (int)((e.GetPosition(this).Y - HeaderHeight) / RowHeight);
        if (!InvokeResourceAt(index)) return;
        Focus(); e.Handled = true;
    }

    public bool InvokeResourceAt(int index)
    {
        if (ItemsSource is null || index < 0 || index >= ItemsSource.Count) return false;
        SelectedResource = ItemsSource[index]; ToolTip = SelectedResource.Details; return true;
    }

    public bool SelectResource(Guid resourceId)
    {
        if (ItemsSource?.FirstOrDefault(item => item.ResourceId == resourceId) is not { } resource) return false;
        SelectedResource = resource;
        ToolTip = resource.Details;
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = (int)((e.GetPosition(this).Y - HeaderHeight) / RowHeight);
        ToolTip = ItemsSource is not null && index >= 0 && index < ItemsSource.Count ? ItemsSource[index].Details : null;
    }

    private static Brush Ink() => Brush("Ux13Ink", Color.FromRgb(16, 39, 54));
    private static Brush Muted() => Brush("Ux13DetailMuted", Color.FromRgb(91, 108, 117));
    private static Brush Brush(string key, Color fallback) =>
        System.Windows.Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
    private static void Text(DrawingContext dc, string value, double size, Brush brush, double x, double y, double maxWidth)
    {
        var text = new FormattedText(value, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI, Microsoft YaHei UI"), size, brush, 1.0)
        { MaxTextWidth = Math.Max(1, maxWidth), Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(text, new Point(x, y));
    }
}
