using System.Windows.Controls;

namespace ScheduleDesk.Desktop.Schedule;

/// <summary>One DIP offset for two pixel-scrolling views of the same VisibleRows collection.</summary>
public sealed class ScheduleScrollCoordinator : IDisposable
{
    private readonly ScrollViewer wbs;
    private readonly ScrollViewer gantt;
    private bool synchronizing;
    public double VerticalOffset { get; private set; }

    public ScheduleScrollCoordinator(ScrollViewer wbs, ScrollViewer gantt)
    {
        this.wbs = wbs;
        this.gantt = gantt;
        wbs.ScrollChanged += OnScrollChanged;
        gantt.ScrollChanged += OnScrollChanged;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (synchronizing || !ReferenceEquals(e.OriginalSource, sender)) return;
        if (Math.Abs(e.VerticalChange) < .01 && Math.Abs(e.ExtentHeightChange) < .01 && Math.Abs(e.ViewportHeightChange) < .01) return;
        var source = (ScrollViewer)sender;
        SetOffset(Math.Abs(e.VerticalChange) > .01 ? source.VerticalOffset : VerticalOffset);
    }

    private void SetOffset(double requested)
    {
        synchronizing = true;
        try
        {
            VerticalOffset = Math.Clamp(requested, 0, Math.Min(wbs.ScrollableHeight, gantt.ScrollableHeight));
            if (Math.Abs(wbs.VerticalOffset - VerticalOffset) > .1) wbs.ScrollToVerticalOffset(VerticalOffset);
            if (Math.Abs(gantt.VerticalOffset - VerticalOffset) > .1) gantt.ScrollToVerticalOffset(VerticalOffset);
        }
        finally { synchronizing = false; }
    }

    public void Dispose()
    {
        wbs.ScrollChanged -= OnScrollChanged;
        gantt.ScrollChanged -= OnScrollChanged;
    }
}
