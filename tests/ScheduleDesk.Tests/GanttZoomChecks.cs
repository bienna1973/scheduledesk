using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;

internal static class GanttZoomChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        var timeline = GanttTimeline.Create(window.ViewModel.Schedule.AllRows);
        check(GanttTimeScale.For(GanttTimePreset.Day) > GanttTimeScale.For(GanttTimePreset.Week) &&
              GanttTimeScale.For(GanttTimePreset.Week) > GanttTimeScale.For(GanttTimePreset.Month) &&
              GanttTimeScale.For(GanttTimePreset.Month) > GanttTimeScale.For(GanttTimePreset.Quarter),
            "UI-03B-1-R1 presets have descending day/week/month/quarter scale");
        check(GanttTimeScale.TickUnit(20)==GanttTickUnit.Day && GanttTimeScale.TickUnit(5)==GanttTickUnit.Week &&
              GanttTimeScale.TickUnit(2.5)==GanttTickUnit.Month && GanttTimeScale.TickUnit(.75)==GanttTickUnit.Quarter,
            "UI-03B-1-R1 time-axis grid interval follows the selected scale");
        var halfDay = timeline.DateTimeAtX(timeline.XFor(new DateTime(2027, 2, 10, 12, 0, 0)));
        check(Math.Abs((halfDay-new DateTime(2027,2,10,12,0,0)).TotalMilliseconds)<1,
            "UI-03B-1-R1 DateTime and DIP/day transforms round-trip fractional days");
        check(GanttTimeScale.Clamp(-100)==GanttTimeScale.Minimum && GanttTimeScale.Clamp(1000)==GanttTimeScale.Maximum &&
              GanttTimeScale.Clamp(double.NaN)==GanttTimeScale.Default && timeline.DayCount*GanttTimeScale.Maximum<20000,
            "UI-03B-1-R1 repeated zoom is bounded and keeps this project canvas below 20,000 DIP");

        var nav=(ListBox)window.FindName("WorkspaceNav");
        nav.SelectedIndex=1;
        window.WindowState=WindowState.Maximized;
        window.Activate();
        pump();
        var view=(ScheduleView)window.FindName("SchedulePage");
        var vm=window.ViewModel.Schedule;
        var taskGrid=(DataGrid)view.FindName("TaskGrid");
        var chart=(GanttChartSurface)view.FindName("GanttSurface");
        var viewport=(ScrollViewer)view.FindName("GanttScroll");
        var scaleLabel=(TextBlock)view.FindName("GanttScaleLabel");
        var visibleIds=vm.VisibleRows.Select(row=>row.TaskId).ToArray();
        var expanded=vm.AllRows.Select(row=>row.IsExpanded).ToArray();
        var taskData=vm.AllRows.Select(row=>(row.TaskId,row.PlannedStart,row.PlannedFinish,row.PlannedDurationDays,row.PercentComplete)).ToArray();
        var selected=vm.AllRows.First(row=>row.Task.Kind==ScheduleDesk.Domain.ScheduleTaskKind.CpmActivity);
        taskGrid.ScrollIntoView(vm.VisibleRows.First());
        pump();
        taskGrid.ScrollIntoView(selected);
        taskGrid.SelectedItem=selected;
        pump();

        var zoomOut=(Button)view.FindName("GanttZoomOut");
        var zoomIn=(Button)view.FindName("GanttZoomIn");
        var fit=(Button)view.FindName("GanttFitProject");
        var presets=new Dictionary<GanttTimePreset,Button>
        {
            [GanttTimePreset.Day]=(Button)view.FindName("ScaleDayButton"),
            [GanttTimePreset.Week]=(Button)view.FindName("ScaleWeekButton"),
            [GanttTimePreset.Month]=(Button)view.FindName("ScaleMonthButton"),
            [GanttTimePreset.Quarter]=(Button)view.FindName("ScaleQuarterButton")
        };
        check(presets.Values.All(button=>button.IsVisible) && zoomIn.IsVisible && zoomOut.IsVisible && fit.IsVisible,
            "UI-03B-1-R1 compact zoom toolbar exposes scale, presets, and fit controls");
        check(Math.Abs(chart.PixelsPerDay-GanttTimeScale.Default)<.001 && scaleLabel.Text.Contains("DIP/日"),
            "UI-03B-1-R1 current horizontal scale is visible in DIP per day");

        viewport.ScrollToHorizontalOffset(Math.Min(200,viewport.ScrollableWidth));
        pump();
        capture(window,Path.Combine(output,"ui03b1-r1-zoom-before.png"));
        var centerX=viewport.ViewportWidth/2;
        var beforeZoomDate=CurrentViewportCenterDate(chart,viewport,centerX);
        zoomIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,zoomIn));
        pump();
        zoomIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,zoomIn));
        pump();
        var afterZoomDate=CurrentViewportCenterDate(chart,viewport,centerX);
        check(chart.PixelsPerDay>GanttTimeScale.Default && Math.Abs((afterZoomDate-beforeZoomDate).TotalSeconds)<2,
            "UI-03B-1-R1 repeated toolbar zoom-in preserves the viewport-center date");
        capture(window,Path.Combine(output,"ui03b1-r1-zoom-after.png"));

        foreach(var (preset,button) in presets)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
            pump();
            check(Math.Abs(chart.PixelsPerDay-GanttTimeScale.For(preset))<.001 && scaleLabel.Text.Contains(chart.PixelsPerDay.ToString("0.#")),
                $"UI-03B-1-R1 {preset} preset updates the time scale");
        }

        viewport.ScrollToHorizontalOffset(Math.Min(140,viewport.ScrollableWidth));
        pump();
        centerX=viewport.ViewportWidth*.32;
        beforeZoomDate=chart.Timeline!.DateTimeAtX(viewport.HorizontalOffset+centerX);
        check(chart.ApplyWheelZoom(viewport,120,true,centerX),"UI-03B-1-R1 Ctrl+wheel requests a zoom action");
        pump();
        afterZoomDate=chart.Timeline!.DateTimeAtX(viewport.HorizontalOffset+centerX);
        check(chart.PixelsPerDay>GanttTimeScale.For(GanttTimePreset.Quarter) && Math.Abs((afterZoomDate-beforeZoomDate).TotalSeconds)<2,
            "UI-03B-1-R1 Ctrl+wheel zooms around the pointer date");
        var wheelScale=chart.PixelsPerDay;
        var wheelOffset=viewport.HorizontalOffset;
        check(!chart.ApplyWheelZoom(viewport,-120,false,centerX) && chart.PixelsPerDay==wheelScale && viewport.HorizontalOffset==wheelOffset,
            "UI-03B-1-R1 ordinary wheel input does not alter time scale or horizontal offset");
        for(var i=0;i<20;i++) chart.ApplyWheelZoom(viewport,120,true,centerX);
        pump();
        check(chart.PixelsPerDay==GanttTimeScale.Maximum,"UI-03B-1-R1 repeated Ctrl+wheel zoom-in stops at the maximum scale");
        for(var i=0;i<40;i++) chart.ApplyWheelZoom(viewport,-120,true,centerX);
        pump();
        check(chart.PixelsPerDay==GanttTimeScale.Minimum,"UI-03B-1-R1 repeated Ctrl+wheel zoom-out stops at the minimum scale");

        // The fit calculation uses the live viewport width, including the current GridSplitter position.
        var splitter=(GridSplitter)view.FindName("WbsSplitter");
        splitter.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        splitter.RaiseEvent(new DragDeltaEventArgs(-35,0){RoutedEvent=Thumb.DragDeltaEvent});
        splitter.RaiseEvent(new DragCompletedEventArgs(-35,0,false){RoutedEvent=Thumb.DragCompletedEvent});
        pump();
        var expectedFit=GanttTimeScale.Fit(timeline.DayCount,viewport.ViewportWidth);
        fit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,fit));
        pump();
        check(Math.Abs(chart.PixelsPerDay-expectedFit)<.001 && Math.Abs(viewport.HorizontalOffset)<.5 &&
              chart.ActualWidth<=viewport.ViewportWidth+.5,
            "UI-03B-1-R1 fit-to-project recomputes scale from the resized Gantt viewport");

        check(vm.SelectedTaskId==selected.TaskId && window.ViewModel.Selection.TaskId==selected.TaskId &&
              vm.VisibleRows.Select(row=>row.TaskId).SequenceEqual(visibleIds) &&
              vm.AllRows.Select(row=>row.IsExpanded).SequenceEqual(expanded),
            "UI-03B-1-R1 zoom operations preserve selected TaskId, WBS expansion, and visible rows");
        check(vm.AllRows.Select(row=>(row.TaskId,row.PlannedStart,row.PlannedFinish,row.PlannedDurationDays,row.PercentComplete)).SequenceEqual(taskData),
            "UI-03B-1-R1 time zoom leaves all Mock dates, durations, and completion values unchanged");

        var dpi=VisualTreeHelper.GetDpi(window);
        window.WindowState=WindowState.Normal;
        window.Width=1280/dpi.DpiScaleX;
        window.Height=720/dpi.DpiScaleY;
        pump();
        var panel=(FrameworkElement)view.FindName("GanttPanel");
        var toolbar=(FrameworkElement)view.FindName("GanttToolbar");
        var toolbarBounds=toolbar.TransformToAncestor(panel).TransformBounds(new Rect(toolbar.RenderSize));
        check(toolbarBounds.Left>=-.5 && toolbarBounds.Right<=panel.ActualWidth+.5 &&
              !((FrameworkElement)view.FindName("GanttWorkspaceLabel")).IsVisible &&
              Equals(fit.Content,"适应"),
            "UI-03B-1-R1 compact toolbar stays inside the 1280x720 Gantt pane");
        window.WindowState=WindowState.Maximized;
        pump();
    }

    private static DateTime CurrentViewportCenterDate(GanttChartSurface chart,ScrollViewer viewport,double centerX) =>
        chart.Timeline!.DateTimeAtX(viewport.HorizontalOffset+centerX);
}
