using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class ActivityInspectorNavigationChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex = 1;
        window.WindowState = WindowState.Maximized;
        window.Activate();
        pump();
        var view = (ScheduleView)window.FindName("SchedulePage");
        var vm = window.ViewModel.Schedule;
        var grid = (DataGrid)view.FindName("TaskGrid");
        var scroll = (ScrollViewer)view.FindName("GanttScroll");
        var inspector = vm.Inspector;
        var steel = vm.AllRows.Single(row => row.WbsCode == "1.2.2.1");
        vm.SearchText = string.Empty;
        ((ComboBox)view.FindName("StatusFilterPicker")).SelectedIndex = 0;
        vm.ExpandAllCommand.Execute(null);
        inspector.IsExpanded = true;
        vm.SelectTask(steel.TaskId);
        ((GanttChartSurface)view.FindName("GanttSurface")).FitToProjectRange(scroll);
        view.UpdateLayout(); pump();

        var relation = inspector.Predecessors.First();
        var targetId = relation.RelatedTaskId;
        var originalOffset = scroll.HorizontalOffset;
        var originalScale = ((GanttChartSurface)view.FindName("GanttSurface")).PixelsPerDay;
        FindButtons(view).Single(button => button.Tag is TaskId id && id == targetId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pump();
        check(vm.SelectedTaskId == targetId && inspector.SelectedTaskId == targetId && window.ViewModel.Selection.TaskId == targetId &&
              Equals(grid.SelectedItem, vm.AllRows.Single(row => row.TaskId == targetId)),
            "UI-03C-2 visible relationship action updates the shared stable TaskId selection across WBS, Gantt, and Inspector");
        check(Math.Abs(scroll.HorizontalOffset - originalOffset) < 1 && Math.Abs(((GanttChartSurface)view.FindName("GanttSurface")).PixelsPerDay - originalScale) < .001,
            "UI-03C-2 visible target avoids unnecessary horizontal movement and preserves Gantt scale");

        vm.SelectTask(steel.TaskId);
        vm.CollapseAllCommand.Execute(null); pump();
        relation = inspector.Predecessors.First(); targetId = relation.RelatedTaskId;
        FindButtons(view).Single(button => button.Tag is TaskId id && id == targetId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pump();
        check(vm.VisibleRows.Any(row => row.TaskId == targetId) && vm.SelectedTaskId == targetId &&
              vm.AllRows.Where(row => row.ParentId is not null && IsAncestor(vm, row.TaskId, targetId)).All(row => row.IsExpanded),
            "UI-03C-2 collapsed ancestor path expands before locating the relationship target");

        vm.SelectTask(steel.TaskId);
        vm.SearchText = "NO-MATCH-FILTER";
        var target = inspector.Predecessors.First(); targetId = target.RelatedTaskId;
        var targetTask = vm.AllRows.Single(row => row.TaskId == targetId).Task;
        var conflicting = targetTask.Status == ScheduleTaskStatus.AtRisk ? ScheduleTaskStatus.Complete : ScheduleTaskStatus.AtRisk;
        ((ComboBox)view.FindName("StatusFilterPicker")).SelectedIndex = conflicting switch
        {
            ScheduleTaskStatus.NotStarted => 1, ScheduleTaskStatus.InProgress => 2,
            ScheduleTaskStatus.AtRisk => 3, ScheduleTaskStatus.Complete => 4, _ => 0
        };
        var originalSearch = vm.SearchText;
        var originalStatus = vm.StatusFilter;
        view.UpdateLayout(); pump();
        FindButtons(view).Single(button => button.Tag is TaskId id && id == targetId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pump();
        check(vm.SearchText == originalSearch && vm.StatusFilter == originalStatus &&
              ((Button)view.FindName("PendingShowAndLocateButton")).IsVisible && vm.SelectedTaskId == targetId,
            "UI-03C-2 filtered relationship target prompts first without silently changing filters and preserves its TaskId");
        ((Button)view.FindName("CancelPendingLocateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); pump();
        check(vm.SearchText == originalSearch && vm.StatusFilter == originalStatus &&
              ((Button)view.FindName("PendingShowAndLocateButton")).Visibility == Visibility.Collapsed,
            "UI-03C-2 cancel leaves original search and status filters unchanged");

        view.RequestTaskLocate(targetId);
        ((Button)view.FindName("PendingShowAndLocateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); pump();
        check(vm.SearchText == string.Empty && vm.StatusFilter is null && vm.VisibleRows.Any(row => row.TaskId == targetId) &&
              ((Button)view.FindName("RestorePreviousFiltersButton")).IsVisible && vm.SelectedTaskId == targetId,
            "UI-03C-2 explicit confirmation temporarily removes only excluding filters and reveals the intended TaskId");
        ((Button)view.FindName("RestorePreviousFiltersButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); pump();
        check(vm.SearchText == originalSearch && vm.StatusFilter == originalStatus && vm.SelectedTaskId == targetId &&
              !vm.VisibleRows.Any(row => row.TaskId == targetId),
            "UI-03C-2 restore reinstates original filters while preserving hidden selection identity");

        var previousSelection = vm.SelectedTaskId;
        view.RequestTaskLocate(new TaskId(Guid.NewGuid()));
        pump();
        check(vm.SelectedTaskId == previousSelection && ((TextBlock)view.FindName("TaskLocateFeedback")).Text.Contains("不存在"),
            "UI-03C-2 invalid relation TaskId reports an explicit error without selecting a different task");
        vm.RestorePreviousFilters();
        ((ComboBox)view.FindName("StatusFilterPicker")).SelectedIndex = 0;
        vm.SearchText = string.Empty;
        vm.ExpandAllCommand.Execute(null);
        vm.SelectTask(steel.TaskId);
        inspector.IsExpanded = true;
        pump();
        var root = (Grid)view.Content;
        check(root.RowDefinitions[4].ActualHeight is >= 132 and <= 360 && inspector.CollapsedSummary.Contains($"前 {inspector.Predecessors.Count} / 后 {inspector.Successors.Count}"),
            "UI-03C-2 Inspector stays within adjustable bounds and collapsed summary shows both direct relationship counts");
        check(FindVisualChildren<ScrollViewer>((DependencyObject)view).Count >= 3,
            "UI-03C-2 basic details and both relationship lists retain independent internal scrolling");

        var splitter = (GridSplitter)view.FindName("InspectorSplitter");
        var before = root.RowDefinitions[4].ActualHeight;
        splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
        splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -36) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, -36, false) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
        root.UpdateLayout(); pump();
        var adjusted = root.RowDefinitions[4].ActualHeight;
        inspector.IsExpanded = false; pump();
        check(root.RowDefinitions[4].ActualHeight <= 70, "UI-03C-2 compact mode releases the workspace body height");
        inspector.IsExpanded = true; pump();
        check(Math.Abs(root.RowDefinitions[4].ActualHeight - adjusted) < 2 && Math.Abs(adjusted - before) > 10,
            $"UI-03C-2 expanded mode restores user-adjusted Inspector height across task context changes (before={before:0.0}, adjusted={adjusted:0.0}, restored={root.RowDefinitions[4].ActualHeight:0.0})");

        ((ScrollViewer)window.FindName("PageScroll")).ScrollToTop();
        capture(window, Path.Combine(output, "ui03c2-maximized.png"));
    }

    private static bool IsAncestor(ScheduleViewModel vm, TaskId ancestorId, TaskId targetId)
    {
        var parent = vm.AllRows.Single(row => row.TaskId == targetId).ParentId;
        while (parent is { } id)
        {
            if (id == ancestorId) return true;
            parent = vm.AllRows.Single(row => row.TaskId == id).ParentId;
        }
        return false;
    }

    private static IEnumerable<Button> FindButtons(DependencyObject parent)
    {
        if (parent is Button button) yield return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in FindButtons(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    private static List<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var result = new List<T>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) result.Add(match);
            result.AddRange(FindVisualChildren<T>(child));
        }
        return result;
    }
}
