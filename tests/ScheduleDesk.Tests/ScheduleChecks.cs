using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class ScheduleChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        var nav=(ListBox)window.FindName("WorkspaceNav");
        nav.SelectedIndex=1; pump();
        var view=(ScheduleView)window.FindName("SchedulePage");
        var vm=window.ViewModel.Schedule;
        check(view.IsVisible,"UI-03A schedule workspace navigates in existing shell");
        check(view.Content is Grid { Margin: var workspaceMargin } && workspaceMargin==new Thickness(22,18,22,18),"UI-03B-1 schedule workspace uses a consistent 22-DIP navigation gutter and outer edges");
        check(vm.IsMock && vm.TaskCount>=15,"UI-03A schedule rows are explicitly Mock");
        check(vm.DataDate==window.ViewModel.Project.DataDate,"UI-03B-1 Gantt Data Date uses the fixed project context date");
        check(vm.VisibleRows.Count==vm.TaskCount,"UI-03A expanded WBS shows each task");
        check(vm.VisibleRows.Select(r=>r.TaskId).Distinct().Count()==vm.TaskCount,"UI-03A every task has a unique stable TaskId");
        check(vm.VisibleRows.Where(r=>r.ParentId is not null).All(r=>vm.VisibleRows.Any(p=>p.TaskId==r.ParentId)),"UI-03A parent-child identity uses TaskId");
        var deep=vm.VisibleRows.Single(r=>r.WbsCode=="1.2.2.1");
        var secondRead=new ScheduleViewModel(new MockScheduleReader(),window.ViewModel.Project.Id,window.ViewModel.Project.DataDate,_=>{});
        check(vm.VisibleRows.Select(r=>r.TaskId).SequenceEqual(secondRead.VisibleRows.Select(r=>r.TaskId)),"UI-03A repeated Mock reads retain stable TaskIds and task order");
        check(deep.Depth==3 && deep.Task.Kind==ScheduleTaskKind.CpmActivity,"UI-03A hierarchy depth and CPM activity kind are distinct");
        check(vm.VisibleRows.Any(r=>r.Task.Kind==ScheduleTaskKind.Summary) && vm.VisibleRows.Any(r=>r.Task.Kind==ScheduleTaskKind.WbsLevel),"UI-03A summary and other WBS levels are not treated as activities");
        var explicitMilestone=vm.AllRows.Single(r=>r.Task.Kind==ScheduleTaskKind.Milestone);
        var zeroDayWbs=vm.AllRows.Single(r=>r.WbsCode=="1.2.X");
        check(explicitMilestone.PlannedDurationDays==0 && ScheduleGanttProjection.GlyphFor(explicitMilestone.Task.Kind)==GanttRowGlyph.MilestoneDiamond,"UI-03B-1 explicit Mock milestone type maps to a diamond");
        check(zeroDayWbs.PlannedDurationDays==0 && ScheduleGanttProjection.GlyphFor(zeroDayWbs.Task.Kind)==GanttRowGlyph.None,"UI-03B-1 zero-day WBS level is not inferred to be a milestone");
        check(ScheduleGanttProjection.GlyphFor(deep.Task.Kind)==GanttRowGlyph.ActivityBar && ScheduleGanttProjection.GlyphFor(vm.AllRows.First(r=>r.Task.Kind==ScheduleTaskKind.Summary).Task.Kind)==GanttRowGlyph.SummaryBracket,"UI-03B-1 activity bars and summary brackets follow explicit task kinds");
        var timeline=GanttTimeline.Create(vm.AllRows);
        check(timeline.XFor(timeline.StartDate)==0 && timeline.DayCount>250 && timeline.ContentWidth>timeline.DayCount,"UI-03B-1 calendar timeline derives an inclusive project range from task dates");
        check(timeline.WeekTicks().Count>30 && timeline.WeekTicks().All(d=>d.DayOfWeek==DayOfWeek.Monday) && timeline.MonthTicks().Contains(new DateOnly(2026,11,1)),"UI-03B-1 timeline exposes weekly and monthly calendar ticks");
        check(timeline.XFor(deep.PlannedStart)==(deep.PlannedStart.DayNumber-timeline.StartDate.DayNumber)*timeline.PixelsPerDay && timeline.WidthFor(explicitMilestone.PlannedStart,explicitMilestone.PlannedFinish)==timeline.PixelsPerDay,"UI-03B-1 task dates map to calendar positions and single-day marker width");
        var tooltip=GanttChartSurface.BuildTaskToolTipText(deep);
        check(tooltip.Contains(deep.Name) && tooltip.Contains(deep.WbsCode) && tooltip.Contains(deep.PlannedStart.ToString("yyyy-MM-dd")) && tooltip.Contains(deep.PlannedFinish.ToString("yyyy-MM-dd")) && tooltip.Contains("39天") && tooltip.Contains("88%"),"UI-03B-1 task tooltip exposes WBS, dates, duration, and completion");
        var indent=(Thickness)new WbsIndentConverter().Convert(3,typeof(Thickness),Binding.DoNothing,System.Globalization.CultureInfo.InvariantCulture);
        check(indent.Left==54 && new WbsIndentConverter().Convert(1,typeof(Thickness),Binding.DoNothing,System.Globalization.CultureInfo.InvariantCulture) is Thickness oneLevel && oneLevel.Left==18,"UI-03A each real parent level indents task names by 18 DIP");
        check(new HasChildrenVisibilityConverter().Convert(false,typeof(Visibility),Binding.DoNothing,System.Globalization.CultureInfo.InvariantCulture).Equals(Visibility.Hidden),"UI-03A leaf rows keep a fixed-width hidden expander placeholder");
        var iconConverter=new WorkspaceIconConverter();
        check(vm.VisibleRows.Count==vm.TaskCount && new[]{"dashboard","schedule","lookahead","forecast","field"}.All(key=>iconConverter.Convert(key,typeof(Geometry),Binding.DoNothing,System.Globalization.CultureInfo.InvariantCulture) is Geometry geometry && !geometry.Bounds.IsEmpty),"UI-03A shell navigation uses five native vector workspace icons");

        var branch=vm.VisibleRows.Single(r=>r.WbsCode=="1.2");
        vm.SelectTask(deep.TaskId);
        vm.ToggleExpandCommand.Execute(branch.TaskId); pump();
        check(!vm.VisibleRows.Any(r=>r.WbsCode.StartsWith("1.2.",StringComparison.Ordinal)),"UI-03A collapse removes only the selected branch descendants");
        check(vm.GanttRows.Select(r=>r.TaskId).SequenceEqual(vm.VisibleRows.Select(r=>r.TaskId)),"UI-03B-1 collapsed Gantt rows match the visible WBS TaskIds");
        check(vm.SelectedTaskId==deep.TaskId && window.ViewModel.Selection.TaskId==deep.TaskId,"UI-03A collapse retains the selected TaskId context");
        vm.ToggleExpandCommand.Execute(branch.TaskId); pump();
        check(vm.VisibleRows.Count==vm.TaskCount,"UI-03A expand restores branch rows by identity");
        vm.CollapseAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Count==1 && vm.VisibleRows[0].WbsCode=="1","UI-03A collapse all preserves the root");
        vm.ExpandAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Count==vm.TaskCount,"UI-03A expand all restores all levels");

        var grid=(DataGrid)view.FindName("TaskGrid");
        var search=(TextBox)view.FindName("TaskSearch");
        var status=(ComboBox)view.FindName("StatusFilterPicker");
        var gantt=(GanttChartSurface)view.FindName("GanttSurface");
        var ganttScroll=(ScrollViewer)view.FindName("GanttScroll");
        pump();
        check(ReferenceEquals(vm.GanttRows,vm.VisibleRows) && ReferenceEquals(gantt.Rows,vm.VisibleRows) && gantt.RangeRows?.Count==vm.TaskCount,"UI-03B-1 Gantt consumes the same visible WBS row objects and full-range date source");
        var mapped=ScheduleGanttProjection.BuildRows(vm.GanttRows);
        check(mapped.Select(p=>p.TaskId).SequenceEqual(vm.VisibleRows.Select(r=>r.TaskId)) && mapped.All(p=>ReferenceEquals(p.Source,vm.VisibleRows[p.VisibleIndex])),"UI-03B-1 visible row placement maps by stable TaskId, with index used only for drawing");
        check(gantt.DataDate==vm.DataDate && ganttScroll.HorizontalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible && gantt.ActualWidth>ganttScroll.ViewportWidth,"UI-03B-1 native timeline shows project Data Date and provides horizontal scrolling");
        gantt.ScrollToDate(ganttScroll,timeline.EndDateExclusive.AddDays(-1));pump();
        check(ganttScroll.HorizontalOffset>0,"UI-03B-1 date-jump adapter scrolls to the selected calendar range");
        gantt.ScrollToDataDate(ganttScroll);ganttScroll.ScrollToLeftEnd();pump();
        check(grid.EnableRowVirtualization && VirtualizingPanel.GetIsVirtualizing(grid) && VirtualizingPanel.GetVirtualizationMode(grid)==VirtualizationMode.Recycling,"UI-03A WPF row virtualization and recycling enabled");
        check(ScrollViewer.GetHorizontalScrollBarVisibility(grid)==ScrollBarVisibility.Disabled && ScrollViewer.GetVerticalScrollBarVisibility(grid)==ScrollBarVisibility.Auto,"UI-03A table keeps all columns in the pane and scrolls rows internally");
        check(grid.IsReadOnly && !grid.CanUserAddRows,"UI-03A task table does not offer editing or formal saving");
        var steel=vm.VisibleRows.Single(r=>r.WbsCode=="1.2.2.1");
        foreach(var (code,expectedIndent) in new[]{("1",0d),("1.2",18d),("1.2.2",36d),("1.2.2.1",54d)}) {
            var row=vm.VisibleRows.Single(r=>r.WbsCode==code);
            check(Math.Abs(ReadTaskNameIndent(grid,row,pump)-expectedIndent)<.1,$"UI-03A realized row {code} displays parent-derived task indentation after virtualized recycling");
        }
        grid.ScrollIntoView(steel); pump();
        if(grid.ItemContainerGenerator.ContainerFromItem(steel) is not DataGridRow steelContainer) throw new InvalidOperationException("UI-03A steel task row did not realize.");
        grid.SelectedItem=steelContainer.Item; pump();
        check(vm.SelectedTaskId==steel.TaskId && window.ViewModel.Selection.TaskId==steel.TaskId && window.ViewModel.Selection.NavigationSource=="schedule","UI-03A DataGrid selection updates global TaskId context");
        check(grid.Focusable && grid.IsTabStop && KeyboardNavigation.GetTabNavigation(grid)==KeyboardNavigationMode.Once,"UI-03A task table participates in native keyboard navigation");
        grid.SelectedItem=steelContainer.Item; pump();
        var selectedId=steel.TaskId;
        search.Text="楼承板与混凝土"; pump();
        check(vm.VisibleRows.Any(r=>r.WbsCode=="1.2.2.2") && vm.VisibleRows.Any(r=>r.WbsCode=="1.2"),"UI-03A name search returns matching task and its WBS ancestors");
        check(vm.GanttRows.Select(r=>r.TaskId).SequenceEqual(vm.VisibleRows.Select(r=>r.TaskId)),"UI-03B-1 filtered Gantt rows match the visible WBS TaskIds and ancestor paths");
        check(vm.SelectedTaskId==selectedId && window.ViewModel.Selection.TaskId==selectedId,"UI-03A search cannot transfer selection to another TaskId");
        check(vm.VisibleRows.All(r=>!r.IsCurrentSelection),"UI-03A a filtered-out selection is not highlighted on a different row");
        vm.ToggleExpandCommand.Execute(vm.VisibleRows.Single(r=>r.WbsCode=="1.2").TaskId); pump();
        check(!vm.VisibleRows.Any(r=>r.WbsCode=="1.2.2.2") && vm.SelectedTaskId==selectedId,"UI-03A filtered matches can still be collapsed without losing selection identity");
        vm.ToggleExpandCommand.Execute(vm.VisibleRows.Single(r=>r.WbsCode=="1.2").TaskId); pump();
        check(vm.VisibleRows.Any(r=>r.WbsCode=="1.2.2.2"),"UI-03A filtered branch can be expanded again");
        vm.CollapseAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Count==1 && vm.SelectedTaskId==selectedId,"UI-03A collapse all applies to active search without transferring selection");
        vm.ExpandAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Any(r=>r.WbsCode=="1.2.2.2") && vm.SelectedTaskId==selectedId,"UI-03A expand all restores matching search paths by stable identity");
        search.Text=""; pump();
        check(vm.VisibleRows.Single(r=>r.TaskId==selectedId).IsCurrentSelection,"UI-03A clearing search restores the same task highlight");
        search.Text="1.3.1"; pump();
        check(vm.VisibleRows.Any(r=>r.WbsCode=="1.3.1"),"UI-03A WBS number search works");
        search.Text=""; pump();
        status.SelectedIndex=3; pump();
        check(vm.StatusFilter==ScheduleTaskStatus.AtRisk && vm.VisibleRows.Any(r=>r.Status==ScheduleTaskStatus.AtRisk),"UI-03A status filter shows matching tasks");
        check(vm.GanttRows.Select(r=>r.TaskId).SequenceEqual(vm.VisibleRows.Select(r=>r.TaskId)),"UI-03B-1 status-filtered Gantt rows match the visible WBS TaskIds");
        check(vm.SelectedTaskId==selectedId && window.ViewModel.Selection.TaskId==selectedId,"UI-03A status filter preserves hidden selected TaskId");
        vm.CollapseAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Count==1 && vm.SelectedTaskId==selectedId,"UI-03A collapse all applies to active status filter");
        vm.ExpandAllCommand.Execute(null); pump();
        check(vm.VisibleRows.Any(r=>r.Status==ScheduleTaskStatus.AtRisk) && vm.SelectedTaskId==selectedId,"UI-03A expand all restores status matches and ancestors");
        status.SelectedIndex=0; pump();
        check(vm.StatusFilter is null && vm.VisibleRows.Count==vm.TaskCount,"UI-03A clearing status filter restores task tree");

        window.WindowState=WindowState.Maximized; window.Activate(); pump();
        var splitter=(GridSplitter)view.FindName("WbsSplitter");
        var layout=(Grid)splitter.Parent;
        var before=layout.ColumnDefinitions[0].ActualWidth;
        var rightBefore=layout.ColumnDefinitions[2].ActualWidth;
        check(Math.Abs(before/(before+rightBefore)-.38)<.02,"UI-03A default adjustable split starts at 38/62");
        splitter.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        splitter.RaiseEvent(new DragDeltaEventArgs(70,0){RoutedEvent=Thumb.DragDeltaEvent});
        splitter.RaiseEvent(new DragCompletedEventArgs(70,0,false){RoutedEvent=Thumb.DragCompletedEvent});
        layout.UpdateLayout(); pump();
        var after=layout.ColumnDefinitions[0].ActualWidth;
        check(Math.Abs(after-before)>20,"UI-03A GridSplitter drag changes the WBS/Gantt reserved-area ratio");
        check(window.WindowState==WindowState.Maximized && view.ActualWidth>0 && view.ActualHeight>0,"UI-03A workspace lays out in maximized window");
        var taskSummary=(TextBlock)view.FindName("TaskSelectionSummary");
        check(taskSummary.IsVisible && taskSummary.TransformToAncestor(view).TransformBounds(new Rect(taskSummary.RenderSize)).Bottom<=view.ActualHeight+.5,"UI-03A task detail interface stays visible at the bottom of the maximized workspace");
        var realized=Enumerable.Range(0,vm.VisibleRows.Count).Count(i=>grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow);
        check(realized<vm.TaskCount && grid.ActualHeight>200,"UI-03A task rows scroll inside a bounded virtualized viewport");
        vm.ExpandAllCommand.Execute(null); search.Text=""; status.SelectedIndex=0; pump();
        grid.ScrollIntoView(vm.VisibleRows.First()); pump();
        ((ScrollViewer)window.FindName("PageScroll")).ScrollToTop(); pump();
        capture(window,System.IO.Path.Combine(output,"ui03b1-maximized.png"));
        var detail=vm.VisibleRows.Single(r=>r.WbsCode=="1.5.2");
        grid.ScrollIntoView(detail); pump();
        check(vm.SelectedTaskId==selectedId,"UI-03A scrolling to a deep virtualized row preserves selected TaskId");
        grid.SelectedItem=detail; pump();
        check(vm.SelectedTaskId==detail.TaskId && window.ViewModel.Selection.TaskId==detail.TaskId,"UI-03A deliberate deep-row selection updates TaskId context");
        var wbsPanel=(FrameworkElement)view.FindName("WbsPanel");
        var ganttPanel=(FrameworkElement)view.FindName("GanttPanel");
        var dpi=VisualTreeHelper.GetDpi(window);
        window.WindowState=WindowState.Normal;
        foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)}) {
            window.Width=size.Item1/dpi.DpiScaleX;window.Height=size.Item2/dpi.DpiScaleY;pump();
            var wbsBounds=wbsPanel.TransformToAncestor(view).TransformBounds(new Rect(wbsPanel.RenderSize));
            var ganttBounds=ganttPanel.TransformToAncestor(view).TransformBounds(new Rect(ganttPanel.RenderSize));
            check(wbsBounds.Left>=21.5 && ganttBounds.Right<=view.ActualWidth-21.5,$"UI-03B-1 {size.Item1}x{size.Item2} WBS and Gantt keep aligned 22-DIP outer gutters");
            check(grid.Columns.Sum(c=>c.ActualWidth)<=grid.ActualWidth+1 && ganttScroll.ViewportWidth>0 && ganttScroll.ScrollableWidth>0,$"UI-03B-1 {size.Item1}x{size.Item2} narrow workspace fits WBS (columns {grid.Columns.Sum(c=>c.ActualWidth):F1}/{grid.ActualWidth:F1}) and keeps timeline scrollable (viewport {ganttScroll.ViewportWidth:F1}, scroll {ganttScroll.ScrollableWidth:F1})");
        }
        window.WindowState=WindowState.Normal; pump();
    }

    private static double ReadTaskNameIndent(DataGrid grid,ScheduleTaskRowViewModel item,Action pump) {
        grid.ScrollIntoView(item);pump();
        if(grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row) throw new InvalidOperationException($"WBS row {item.WbsCode} did not realize.");
        var cell=FindVisualChildren<DataGridCell>(row).FirstOrDefault(c=>Equals(c.Column.Header,"任务 / 类型"))??throw new InvalidOperationException("WBS task-name cell did not realize.");
        return FindVisualChild<StackPanel>(cell)?.Margin.Left??throw new InvalidOperationException("WBS task-name layout panel did not realize.");
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T:DependencyObject {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match)return match;
            if(FindVisualChild<T>(child) is { } nested)return nested;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T:DependencyObject {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match)yield return match;
            foreach(var nested in FindVisualChildren<T>(child))yield return nested;
        }
    }

}
