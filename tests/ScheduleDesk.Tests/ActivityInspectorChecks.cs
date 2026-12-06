using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class ActivityInspectorChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex = 1;
        pump();
        window.WindowState = WindowState.Maximized;
        window.Activate();
        pump();
        var view = (ScheduleView)window.FindName("SchedulePage");
        var vm = window.ViewModel.Schedule;
        var inspector = vm.Inspector;

        var steel = vm.AllRows.Single(row => row.WbsCode == "1.2.2.1");
        vm.SelectTask(steel.TaskId);
        pump();
        check(inspector.SelectedTaskId == steel.TaskId && inspector.SelectedTask?.Id == steel.TaskId && window.ViewModel.Selection.TaskId == steel.TaskId,
            "UI-03C-1 inspector and global SelectionContext follow stable TaskId");
        check(inspector.WbsCode == steel.WbsCode && inspector.Name == steel.Name && inspector.TaskIdLabel == steel.TaskId.Value.ToString("D"),
            "UI-03C-1 selected task identity is displayed without row-index identity");
        check(inspector.KindLabel == "CPM活动 · Mock" && inspector.ParentLabel.Contains("主体结构施工") && inspector.StatusLabel == "进行中",
            "UI-03C-1 kind, parent work item, and state derive from shared task source");
        check(inspector.WorkContent == steel.Task.Description && inspector.WorkScope == "未录入" &&
              inspector.PlannedStartLabel == steel.PlannedStart.ToString("yyyy-MM-dd") &&
              inspector.PlannedFinishLabel == steel.PlannedFinish.ToString("yyyy-MM-dd") &&
              inspector.PlannedDurationLabel == "39 天" && inspector.PercentLabel == "88%",
            "UI-03C-1 basic details use Mock task values and explicitly mark missing scope");

        var expectedBefore = vm.Relations.Where(relation => relation.SuccessorId == steel.TaskId).ToArray();
        var expectedAfter = vm.Relations.Where(relation => relation.PredecessorId == steel.TaskId).ToArray();
        check(inspector.Predecessors.Count == expectedBefore.Length && inspector.Successors.Count == expectedAfter.Length &&
              inspector.Predecessors.All(item => expectedBefore.Any(relation => relation.PredecessorId == item.RelatedTaskId && relation.TypeLabel == item.RelationType && relation.Scope == item.Scope)) &&
              inspector.Successors.All(item => expectedAfter.Any(relation => relation.SuccessorId == item.RelatedTaskId && relation.TypeLabel == item.RelationType && relation.Scope == item.Scope)),
            "UI-03C-1 all direct relationships are projected from the shared readonly Mock relation source");
        check(inspector.Successors.Any(item => item.RelationType == "SS" && item.LagLabel == "+3 天" && item.ScopeLabel == "CPM逻辑关系 · Mock") &&
              inspector.Successors.Any(item => item.RelationType == "SS" && item.LagLabel == "+25 天"),
            "UI-03C-1 relation type, positive Lag unit, and CPM Mock scope are visible");
        var coordinationSource = vm.Relations[0];
        var coordinationItem = new ActivityInspectorRelationItem(coordinationSource.PredecessorId,
            coordinationSource with { Scope = ScheduleRelationScope.FieldCoordination },
            vm.AllRows.Single(row => row.TaskId == coordinationSource.PredecessorId).Task);
        check(coordinationItem.ScopeLabel == "现场执行协同 · Mock" && coordinationItem.Scope != inspector.Successors.First().Scope,
            "UI-03C-1 field coordination scope remains visually distinct from CPM logic Mock");
        var roof = vm.AllRows.Single(row => row.WbsCode == "1.4.1");
        vm.SelectTask(roof.TaskId);
        check(inspector.Predecessors.Any(item => item.RelationType == "FF" && item.LagLabel == "-2 天" && item.Scope == ScheduleRelationScope.CpmLogic) &&
              inspector.Successors.Any(item => item.RelationType == "SF" && item.LagLabel == "+19 天"),
            "UI-03C-1 inspector handles negative and positive Lag across distinct relationship types");
        vm.SelectTask(steel.TaskId);

        vm.SearchText = "设备就位与接管";
        pump();
        check(vm.SelectedTaskId == steel.TaskId && inspector.SelectedTaskId == steel.TaskId &&
              inspector.Successors.Count == expectedAfter.Length && inspector.Successors.All(item => item.VisibilityLabel == "当前已折叠或筛选隐藏"),
            "UI-03C-1 filtered endpoint remains in inspector by TaskId and is marked hidden");
        vm.SearchText = "";
        vm.CollapseAllCommand.Execute(null);
        pump();
        check(inspector.Predecessors.Count == expectedBefore.Length && inspector.Predecessors.All(item => item.VisibilityLabel == "当前已折叠或筛选隐藏"),
            "UI-03C-1 collapsed endpoint relations remain available and visibly marked");
        vm.ExpandAllCommand.Execute(null);
        inspector.SetViewportTaskIds([steel.TaskId]);
        check(inspector.Successors.All(item => item.VisibilityLabel == "超出当前滚动视口"),
            "UI-03C-1 scrolled-out relation endpoints are identified separately from filtered tasks");
        inspector.SetViewportTaskIds(vm.VisibleRows.Select(row => row.TaskId));
        check(inspector.Successors.All(item => item.VisibilityLabel == "当前可见"),
            "UI-03C-1 relation visibility updates from current WBS viewport TaskIds");

        var root = vm.AllRows.Single(row => row.WbsCode == "1");
        vm.SelectTask(root.TaskId);
        check(inspector.Predecessors.Count == 0 && inspector.Successors.Count == 0,
            "UI-03C-1 a task with no direct relations keeps explicit empty predecessor and successor states");
        var noRelationsVisibility = (Visibility)new CountToVisibilityConverter().Convert(0, typeof(Visibility), null!, System.Globalization.CultureInfo.InvariantCulture);
        var hasRelationsVisibility = (Visibility)new CountToVisibilityConverter().Convert(1, typeof(Visibility), null!, System.Globalization.CultureInfo.InvariantCulture);
        check(noRelationsVisibility == Visibility.Visible && hasRelationsVisibility == Visibility.Collapsed,
            "UI-03C-1 empty relation prompt appears only when that direction has no direct relations");

        vm.SelectTask(steel.TaskId);
        var summary = (TextBlock)view.FindName("TaskSelectionSummary");
        var details = (Grid)view.FindName("InspectorDetailsGrid");
        inspector.IsExpanded = false;
        pump();
        check(!details.IsVisible && summary.IsVisible && summary.Text.Contains(steel.Name) && summary.Text.Contains("进行中"),
            "UI-03C-1 collapsed inspector retains selected task name and status");
        inspector.IsExpanded = true;
        pump();
        check(details.IsVisible && ((Button)view.FindName("InspectorToggle")).Content.ToString() == "收起详情",
            "UI-03C-1 inspector expands and collapses through bound view state");

        var rootGrid = (Grid)view.Content;
        var splitter = (GridSplitter)view.FindName("InspectorSplitter");
        var beforeHeight = rootGrid.RowDefinitions[4].ActualHeight;
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(0, -45) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(0, -45, false) { RoutedEvent = Thumb.DragCompletedEvent });
        rootGrid.UpdateLayout();
        pump();
        check(splitter.ResizeDirection == GridResizeDirection.Rows && Math.Abs(rootGrid.RowDefinitions[4].ActualHeight - beforeHeight) > 10,
            "UI-03C-1 horizontal inspector splitter adjusts its allocated height");
        check(vm.Relations.Count == 13 && ReferenceEquals(vm.Relations, new MockScheduleReader().ReadRelations(window.ViewModel.Project.Id)),
            "UI-03C-1 inspector does not create or mutate a second relationship data source");

        var detailsRow = vm.AllRows.Single(row => row.WbsCode == "1.2.2.1");
        vm.SelectTask(detailsRow.TaskId);
        vm.ExpandAllCommand.Execute(null);
        inspector.IsExpanded = true;
        var taskGrid = (DataGrid)view.FindName("TaskGrid");
        taskGrid.ScrollIntoView(vm.AllRows.Single(row => row.WbsCode == "1.2.1"));
        taskGrid.UpdateLayout();
        pump();
        pump();
        check(inspector.Predecessors.Any(item => item.VisibilityLabel == "当前可见"),
            "UI-03C-1 real WBS scrolling updates endpoint viewport status");
        ((ScrollViewer)window.FindName("PageScroll")).ScrollToTop();
        pump();
        capture(window, Path.Combine(output, "ui03c1-maximized.png"));
    }

}
