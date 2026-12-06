using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class GanttSyncChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex=1;
        window.WindowState=WindowState.Maximized;
        pump();
        var view=(ScheduleView)window.FindName("SchedulePage");
        var vm=window.ViewModel.Schedule;
        vm.SearchText="";vm.StatusFilter=null;vm.ExpandAllCommand.Execute(null);
        var data=vm.AllRows.Select(row=>row.Task).ToArray();
        var grid=(DataGrid)view.FindName("TaskGrid");
        var wbs=Find<ScrollViewer>(grid)!;
        var gantt=(ScrollViewer)view.FindName("GanttScroll");
        var axisScroll=(ScrollViewer)view.FindName("GanttAxisScroll");
        var axis=(GanttChartSurface)view.FindName("GanttAxis");
        var chart=(GanttChartSurface)view.FindName("GanttSurface");
        var locate=(Button)view.FindName("LocateTaskButton");
        var reveal=(Button)view.FindName("RevealLocateTaskButton");
        chart.SetTimeScale(GanttTimeScale.Default);
        pump();
        check(ReferenceEquals(chart.Rows,vm.VisibleRows) && ReferenceEquals(vm.GanttRows,vm.VisibleRows),"UI-03B-2 both panes share one visible TaskId sequence");
        check(VirtualizingPanel.GetScrollUnit(grid)==ScrollUnit.Pixel && grid.EnableRowVirtualization && ScrollViewer.GetCanContentScroll(grid),"UI-03B-2 WBS keeps recycling virtualization with DIP pixel scrolling");
        check(!chart.ShowAxis && axis.AxisOnly && axisScroll.VerticalScrollBarVisibility==ScrollBarVisibility.Disabled,"UI-03B-2 calendar header is separate from the scrolling task body");
        check(Math.Abs(wbs.ViewportHeight-gantt.ViewportHeight)<1,$"UI-03B-2 task viewport heights align ({wbs.ViewportHeight:F2}/{gantt.ViewportHeight:F2})");
        var axisTop=axisScroll.TransformToAncestor(view).Transform(new Point()).Y;
        var header=Find<DataGridColumnHeader>(grid)!;
        var headerTop=header.TransformToAncestor(view).Transform(new Point()).Y;
        var eventCount=0;
        ScrollChangedEventHandler count=(_,e)=>{if(Math.Abs(e.VerticalChange)>.01)eventCount++;};
        wbs.ScrollChanged+=count;gantt.ScrollChanged+=count;
        foreach(var offset in new[]{23.5,93,Math.Min(wbs.ScrollableHeight,gantt.ScrollableHeight)/2,10000d,0})
        {
            wbs.ScrollToVerticalOffset(offset);pump();pump();
            CheckAlignment($"WBS scroll {offset:F1}");
            gantt.ScrollToVerticalOffset(Math.Min(gantt.ScrollableHeight,offset+37));pump();pump();
            CheckAlignment($"Gantt scroll {offset+37:F1}");
        }
        var settledCount=eventCount;pump();pump();
        check(eventCount==settledCount && eventCount<60,"UI-03B-2 scroll coordination settles without feedback loops");
        wbs.ScrollChanged-=count;gantt.ScrollChanged-=count;
        check(Math.Abs(axisScroll.TransformToAncestor(view).Transform(new Point()).Y-axisTop)<.1 && Math.Abs(header.TransformToAncestor(view).Transform(new Point()).Y-headerTop)<.1,"UI-03B-2 WBS headers and calendar remain fixed during vertical scrolling");
        gantt.ScrollToHorizontalOffset(130);pump();pump();
        check(Math.Abs(gantt.HorizontalOffset-axisScroll.HorizontalOffset)<.5,"UI-03B-2 fixed calendar shares the task body's horizontal date offset");

        var deep=vm.AllRows.Single(row=>row.WbsCode=="1.2.2.1");
        grid.SelectedItem=deep;pump();
        check(vm.SelectedTaskId==deep.TaskId && deep.IsCurrentSelection && window.ViewModel.Selection.TaskId==deep.TaskId,"UI-03B-2 WBS selection highlights the shared Gantt TaskId");
        var horizontalBefore=gantt.HorizontalOffset;
        foreach(var kind in new[]{ScheduleTaskKind.CpmActivity,ScheduleTaskKind.Summary,ScheduleTaskKind.Milestone})
        {
            var row=vm.VisibleRows.First(item=>item.Task.Kind==kind);
            check(chart.InvokeTaskAt(GlyphPoint(row)),$"UI-03B-2 {kind} glyph accepts native hit-test selection");pump();
            check(vm.SelectedTaskId==row.TaskId && ReferenceEquals(grid.SelectedItem,row) && window.ViewModel.Selection.TaskId==row.TaskId,$"UI-03B-2 {kind} Gantt click selects the same WBS object by TaskId");
        }
        check(Math.Abs(gantt.HorizontalOffset-horizontalBefore)<.1,"UI-03B-2 selection alone does not change the horizontal date viewport");
        var selectedId=vm.SelectedTaskId;
        var emptyRow=vm.VisibleRows.Single(row=>row.Task.Kind==ScheduleTaskKind.WbsLevel);
        check(!chart.InvokeTaskAt(new Point(chart.Timeline!.ContentWidth-1,vm.VisibleRows.IndexOf(emptyRow)*46+23)) && !axis.InvokeTaskAt(new Point(10,10)) && vm.SelectedTaskId==selectedId,"UI-03B-2 blank space, WBS-only rows, and calendar cannot select unrelated tasks");

        chart.SetTimeScale(20);gantt.ScrollToLeftEnd();pump();
        var late=vm.AllRows.Single(row=>row.WbsCode=="1.5.2");
        vm.SelectTask(late.TaskId);pump();Click(locate);pump();pump();
        check(IsInHorizontalView(late) && chart.PixelsPerDay==20,"UI-03B-2 locate centers a later activity without changing its scale");
        var locatedOffset=gantt.HorizontalOffset;Click(locate);pump();
        check(Math.Abs(gantt.HorizontalOffset-locatedOffset)<.1,"UI-03B-2 locating an already visible task avoids extra horizontal scrolling");
        vm.SelectTask(deep.TaskId);gantt.ScrollToLeftEnd();pump();Click(locate);pump();
        var taskCenter=chart.Timeline!.XFor(deep.PlannedStart)+chart.Timeline.WidthFor(deep.PlannedStart,deep.PlannedFinish)/2;
        check(Math.Abs(taskCenter-(gantt.HorizontalOffset+gantt.ViewportWidth/2))<.75,"UI-03B-2 a task fitting the viewport is centered when project boundaries permit");
        var root=vm.AllRows.First();vm.SelectTask(root.TaskId);gantt.ScrollToRightEnd();pump();Click(locate);pump();
        check(gantt.HorizontalOffset<=chart.Timeline!.XFor(root.PlannedStart)+.5 && chart.PixelsPerDay==20,"UI-03B-2 long summary locates its start and preserves zoom");
        var milestone=vm.AllRows.Single(row=>row.Task.Kind==ScheduleTaskKind.Milestone);
        vm.SelectTask(milestone.TaskId);gantt.ScrollToLeftEnd();pump();Click(locate);pump();
        check(IsInHorizontalView(milestone),"UI-03B-2 milestone locates its explicit milestone date");

        vm.SelectTask(deep.TaskId);vm.CollapseAllCommand.Execute(null);pump();
        check(vm.SelectedTaskId==deep.TaskId && grid.SelectedItem is null && vm.VisibleRows.All(row=>!row.IsCurrentSelection),"UI-03B-2 collapsed selection keeps its real TaskId without highlighting another WBS row");
        Click(locate);pump();pump();
        check(vm.SelectedVisibleTask==deep && ReferenceEquals(grid.SelectedItem,deep) && vm.AllRows.Where(row=>row.WbsCode is "1" or "1.2" or "1.2.2").All(row=>row.IsExpanded),"UI-03B-2 explicit locate expands the selected ancestor path");
        vm.SearchText="1.5.2";pump();Click(locate);pump();
        check(vm.SearchText=="1.5.2" && vm.SelectedTaskId==deep.TaskId && grid.SelectedItem is null && ((TextBlock)view.FindName("TaskLocateFeedback")).IsVisible,"UI-03B-2 locate does not silently clear a filter hiding the selection");
        grid.SelectedItem=late;pump();
        check(!((TextBlock)view.FindName("TaskLocateFeedback")).IsVisible,"UI-03B-2 selecting a visible task clears obsolete hidden-task feedback");
        vm.SelectTask(deep.TaskId);pump();
        Click(reveal);pump();pump();
        check(vm.SearchText=="" && vm.StatusFilter is null && ReferenceEquals(grid.SelectedItem,deep),"UI-03B-2 separate reveal-and-locate explicitly clears filters and restores the same TaskId");
        vm.StatusFilter=ScheduleTaskStatus.AtRisk;vm.ExpandAllCommand.Execute(null);pump();
        var risk=vm.VisibleRows.First(row=>row.Status==ScheduleTaskStatus.AtRisk);
        chart.InvokeTaskAt(GlyphPoint(risk));pump();
        check(vm.SelectedTaskId==risk.TaskId && ReferenceEquals(grid.SelectedItem,risk) && chart.Rows!.Select(row=>row.TaskId).SequenceEqual(vm.VisibleRows.Select(row=>row.TaskId)),"UI-03B-2 filtered Gantt hit tests retain the visible WBS TaskId mapping");
        vm.SearchText="楼承板";pump();CheckAlignment("filtered visible rows");
        vm.SearchText="";vm.StatusFilter=null;vm.ExpandAllCommand.Execute(null);pump();

        var splitter=(GridSplitter)view.FindName("WbsSplitter");
        splitter.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        splitter.RaiseEvent(new DragDeltaEventArgs(-25,0){RoutedEvent=Thumb.DragDeltaEvent});
        splitter.RaiseEvent(new DragCompletedEventArgs(-25,0,false){RoutedEvent=Thumb.DragCompletedEvent});pump();
        gantt.ScrollToVerticalOffset(105);pump();pump();CheckAlignment("after GridSplitter resize");
        check(Math.Abs(axis.PixelsPerDay-chart.PixelsPerDay)<.001 && Math.Abs(axisScroll.HorizontalOffset-gantt.HorizontalOffset)<.5,"UI-03B-2 splitter keeps fixed axis and body on one date scale");
        foreach(var preset in Enum.GetValues<GanttTimePreset>())
        {
            chart.SetTimeScaleAnchored(gantt,GanttTimeScale.For(preset));pump();pump();
            check(axis.PixelsPerDay==chart.PixelsPerDay && Math.Abs(axisScroll.HorizontalOffset-gantt.HorizontalOffset)<.5,$"UI-03B-2 {preset} zoom keeps the frozen calendar and bars date-aligned");
        }
        var dpi=VisualTreeHelper.GetDpi(window);
        chart.SetTimeScale(5);window.WindowState=WindowState.Normal;
        foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)})
        {
            window.Width=size.Item1/dpi.DpiScaleX;window.Height=size.Item2/dpi.DpiScaleY;pump();
            gantt.ScrollToVerticalOffset(137);pump();pump();CheckAlignment($"{size.Item1}x{size.Item2}");
        }
        window.WindowState=WindowState.Maximized;pump();
        var zoom=(ComboBox)window.FindName("ZoomPicker");
        foreach(var index in new[]{0,2,1})
        {
            zoom.SelectedIndex=index;pump();gantt.ScrollToVerticalOffset(73);pump();pump();CheckAlignment($"application zoom {window.ViewModel.UiScale:P0}");
        }
        check(vm.AllRows.Select(row=>row.Task).SequenceEqual(data),"UI-03B-2 synchronization and navigation leave every Mock business value unchanged");

        Click((Button)view.FindName("ScaleWeekButton"));gantt.ScrollToLeftEnd();vm.SelectTask(deep.TaskId);pump();
        wbs.ScrollToVerticalOffset(92);pump();pump();CheckAlignment("delivery view");
        capture(window,Path.Combine(output,"ui03b2-maximized.png"));

        void CheckAlignment(string action)
        {
            check(Math.Abs(wbs.VerticalOffset-gantt.VerticalOffset)<.75,$"UI-03B-2 {action}: shared vertical DIP offset ({wbs.VerticalOffset:F2}/{gantt.VerticalOffset:F2})");
            var realized=vm.VisibleRows.Select((row,index)=>(row,index,container:grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow)).FirstOrDefault(item=>item.container is {IsVisible:true});
            if(realized.container is null)throw new Exception("No virtualized WBS row realized for alignment measurement.");
            var wbsY=realized.container.TransformToAncestor(view).Transform(new Point()).Y;
            var ganttY=chart.TransformToAncestor(view).Transform(new Point(0,realized.index*46)).Y;
            check(Math.Abs(wbsY-ganttY)<1.1,$"UI-03B-2 {action}: realized TaskId {realized.row.TaskId.Value:D} row alignment ({wbsY:F2}/{ganttY:F2})");
        }
        Point GlyphPoint(ScheduleTaskRowViewModel row)
        {
            var x=chart.Timeline!.XFor(row.PlannedStart);
            if(row.Task.Kind==ScheduleTaskKind.Milestone)x=chart.Timeline.XFor(row.PlannedStart.ToDateTime(new TimeOnly(12,0)));
            else x+=Math.Min(10,chart.Timeline.WidthFor(row.PlannedStart,row.PlannedFinish)/2);
            return new(x,vm.VisibleRows.IndexOf(row)*46+(row.Task.Kind==ScheduleTaskKind.Summary?21:23));
        }
        bool IsInHorizontalView(ScheduleTaskRowViewModel row)
        {
            var start=chart.Timeline!.XFor(row.PlannedStart);
            var end=start+chart.Timeline.WidthFor(row.PlannedStart,row.PlannedFinish);
            return start>=gantt.HorizontalOffset-.5 && end<=gantt.HorizontalOffset+gantt.ViewportWidth+.5;
        }
    }
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
    private static T? Find<T>(DependencyObject parent) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match)return match;
            if(Find<T>(child) is {} nested)return nested;
        }
        return null;
    }
}
