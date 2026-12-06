using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Lookahead;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class RollingPlanLinkChecks
{
    public static void Run(MainWindow window, string output, Action<bool, string> check, Action pump, Action<Window, string> capture)
    {
        var shell = window.ViewModel;
        var nav = (ListBox)window.FindName("WorkspaceNav");
        var schedulePage = (ScheduleView)window.FindName("SchedulePage");
        var rollingPage = (RollingPlanView)window.FindName("RollingPlanPage");
        var schedule = shell.Schedule;
        var rolling = shell.RollingPlan;
        var linkedId = schedule.AllRows.Single(row => row.WbsCode == "1.3.1").TaskId;
        var linkedTasks = rolling.FindTasksForScheduleTask(linkedId);
        check(linkedTasks.Count == 3 && linkedTasks.Select(task => task.Id).Distinct().Count() == 3,
            "UI-04B one CPM TaskId resolves every linked RollingTaskId through explicit identity references");
        check(rolling.AllTasks.Single(task => task.Name == "材料堆场与吊装通道协调").RelatedScheduleTaskId is null,
            "UI-04B unlinked execution item remains explicit and independent of name inference");

        var stale = new TaskId(Guid.NewGuid());
        var invalidReader = new OneTaskRollingReader(new RollingPlanTask(new RollingTaskId(Guid.NewGuid()), 1, 0, 1, "失效关联测试", "测试", "测试区域", "测试责任方",
            RollingExecutionStatus.Planned, RollingRiskLevel.None, "仅用于异常身份校验", stale));
        var invalidViewModel = new RollingPlanViewModel(invalidReader, shell.Project, new MockScheduleReader());
        check(invalidViewModel.SelectedTask?.HasInvalidScheduleReference == true && !invalidViewModel.SelectedTask.HasRelatedScheduleTask &&
              invalidViewModel.SelectedTask.RelatedWorkItemLabel.Contains("不可用"),
            "UI-04B stale CPM TaskId is safely identified without crashing or guessing a replacement");
        var initialRollingSelection = rolling.SelectedTaskId;
        check(!window.NavigateToRollingTask(new RollingTaskId(Guid.NewGuid())) && rolling.SelectedTaskId == initialRollingSelection,
            "UI-04B unknown RollingTaskId is rejected without selecting a different execution item");

        nav.SelectedIndex = 2; pump();
        rolling.SearchText = "桥架与干线"; rolling.StatusFilterKey = "all"; pump();
        var sourceRolling = linkedTasks[0];
        var sourceList = (ItemsControl)rollingPage.FindName(sourceRolling.WeekNumber switch
        {
            1 => "WeekOneTaskList", 2 => "WeekTwoTaskList", _ => "WeekThreeTaskList"
        });
        var sourceContainer = sourceList.ItemContainerGenerator.ContainerFromItem(sourceRolling) as DependencyObject ?? throw new InvalidOperationException("Linked rolling card was not realized.");
        var cardButtons = FindButtons(sourceContainer);
        var cardButton = cardButtons.First(button => button.DataContext is RollingTaskCardViewModel);
        schedule.SearchText = "桥架与干线";
        Invoke(cardButton); pump();
        var showMain = FindButtons(sourceContainer).First(button => button.Tag is TaskId);
        Invoke(showMain); pump();
        pump();
        check(shell.Current.Key == "schedule" && schedule.SelectedTaskId == linkedId && shell.Selection.TaskId == linkedId && schedule.Inspector.SelectedTaskId == linkedId,
            "UI-04B rolling card main-plan action switches workspaces and updates one shared CPM selection");
        check(schedule.Inspector.RelatedRollingTasks.Select(task => task.Id).ToHashSet().SetEquals(linkedTasks.Select(task => task.Id)),
            "UI-04B Activity Inspector displays the complete many-to-one rolling-task set");
        check(schedule.Inspector.Predecessors.Count + schedule.Inspector.Successors.Count > 0,
            "UI-04B master-plan jump updates the existing Activity Inspector relationship context");
        check(schedule.SearchText == "桥架与干线" && rolling.SearchText == "桥架与干线",
            "UI-04B workspace switches retain both workspaces' active search conditions");

        var inspectorList = (ItemsControl)schedulePage.FindName("RelatedRollingTasksList");
        inspectorList.UpdateLayout();
        var target = linkedTasks[^1];
        var rollingLink = FindButton(inspectorList, target) ?? throw new InvalidOperationException("Related rolling task link was not realized.");
        Invoke(rollingLink); pump();
        check(shell.Current.Key == "lookahead" && rolling.SelectedTaskId == target.Id && ReferenceEquals(rolling.SelectedTask, target),
            "UI-04B Inspector link switches back and selects the exact stable RollingTaskId");

        var gantt = (GanttChartSurface)schedulePage.FindName("GanttSurface");
        nav.SelectedIndex = 1; pump();
        Invoke((Button)schedulePage.FindName("ScaleMonthButton")); pump();
        var preservedScale = gantt.PixelsPerDay;
        schedule.CollapseAllCommand.Execute(null); pump();
        check(window.NavigateToScheduleTask(linkedId), "UI-04B collapsed WBS target accepts explicit navigation"); pump();
        check(schedule.VisibleRows.Any(row => row.TaskId == linkedId), "UI-04B master-plan location expands the required ancestor path by stable TaskId");
        schedule.CollapseAllCommand.Execute(null); pump();
        var collapsedStateAfterLocate = schedule.AllRows.Select(row => row.IsExpanded).ToArray();
        nav.SelectedIndex = 2; pump();
        var rollingScrolls = new[] { "WeekOneScrollViewer", "WeekTwoScrollViewer", "WeekThreeScrollViewer" }
            .Select(name => ((ScrollViewer)rollingPage.FindName(name)).VerticalOffset).ToArray();
        nav.SelectedIndex = 1; pump();
        check(Math.Abs(gantt.PixelsPerDay - preservedScale) < .001 && schedule.AllRows.Select(row => row.IsExpanded).SequenceEqual(collapsedStateAfterLocate),
            "UI-04B switching workspaces retains Gantt scale and WBS expand/collapse state");
        nav.SelectedIndex = 2; pump();
        check(rolling.SelectedTaskId == target.Id && rolling.StatusFilterKey == "all" &&
              rollingScrolls.SequenceEqual(new[] { "WeekOneScrollViewer", "WeekTwoScrollViewer", "WeekThreeScrollViewer" }.Select(name => ((ScrollViewer)rollingPage.FindName(name)).VerticalOffset)),
            "UI-04B repeated navigation retains selected execution item and week-lane scroll offsets");

        rolling.StatusFilterKey = "Blocked";
        var previousRollingSelection = rolling.SelectedTaskId;
        check(window.NavigateToRollingTask(target.Id), "UI-04B explicit navigation accepts a known rolling task even when currently filtered");
        pump();
        check(rolling.SelectedTaskId == target.Id && !rolling.IsSelectedTaskVisible && rolling.StatusFilterKey == "Blocked" &&
              ((TextBlock)rollingPage.FindName("CrossWorkspaceFeedback")).Visibility == Visibility.Visible,
            "UI-04B filtered rolling target keeps its stable selection and original filter with a clear visibility hint");
        rolling.StatusFilterKey = "all"; rolling.SearchText = string.Empty;
        check(rolling.SelectedTaskId == target.Id && previousRollingSelection == target.Id, "UI-04B clearing rolling filters restores card visibility without changing selected identity");

        nav.SelectedIndex = 1; pump();
        var scheduleSearch = (TextBox)schedulePage.FindName("TaskSearch");
        if (scheduleSearch is null) schedule.SearchText = "no matching CPM task";
        else scheduleSearch.Text = "no matching CPM task";
        var originalFilter = schedule.SearchText;
        check(window.NavigateToScheduleTask(linkedId), "UI-04B known CPM link can request navigation while excluded by an existing schedule filter");
        pump();
        check(schedule.SelectedTaskId == linkedId && schedule.SearchText == originalFilter &&
              ((Button)schedulePage.FindName("PendingShowAndLocateButton")).Visibility == Visibility.Visible,
            "UI-04B filtered CPM target prompts before changing search and preserves the TaskId context");
        var cancel = (Button)schedulePage.FindName("CancelPendingLocateButton");
        Invoke(cancel); pump();
        check(schedule.SearchText == originalFilter && schedule.SelectedTaskId == linkedId,
            "UI-04B cancelling hidden-target location leaves original filters intact");
        check(window.NavigateToScheduleTask(linkedId), "UI-04B can repeat the explicit schedule location request"); pump();
        Invoke((Button)schedulePage.FindName("PendingShowAndLocateButton")); pump();
        check(string.IsNullOrEmpty(schedule.SearchText) && ((Button)schedulePage.FindName("RestorePreviousFiltersButton")).IsVisible,
            "UI-04B confirmed hidden-target location temporarily reveals the CPM task and offers filter recovery");
        Invoke((Button)schedulePage.FindName("RestorePreviousFiltersButton")); pump();
        check(schedule.SearchText == originalFilter && schedule.SelectedTaskId == linkedId,
            "UI-04B restoring prior filters retains original conditions and selected TaskId");
        check(!window.NavigateToScheduleTask(new TaskId(Guid.NewGuid())) && schedule.SearchText == originalFilter,
            "UI-04B invalid CPM TaskId is rejected without clearing filters or selecting another row");

        schedule.SearchText = string.Empty;
        var unlinkedScheduleTask = schedule.AllRows.First(row => rolling.FindTasksForScheduleTask(row.TaskId).Count == 0);
        schedule.SelectTask(unlinkedScheduleTask.TaskId); pump();
        check(schedule.Inspector.RelatedRollingTasks.Count == 0 && schedule.Inspector.RelatedRollingTaskCountLabel == "暂无关联三周任务",
            "UI-04B CPM task without rolling links states that none exist instead of inventing entries");
        schedule.SelectTask(linkedId); pump();
        Invoke((Button)schedulePage.FindName("RelatedRollingTasksHeaderButton")); pump();
        check(((ScrollViewer)schedulePage.FindName("InspectorTaskInfoScroll")).ScrollableHeight <= 0.5 ||
              ((ScrollViewer)schedulePage.FindName("InspectorTaskInfoScroll")).VerticalOffset > 0,
            "UI-04B related-task entry reveals its compact list in the existing Activity Inspector");
        var scheduleRoot = (Grid)schedulePage.FindName("ScheduleRootGrid");
        scheduleRoot.RowDefinitions[4].Height = new GridLength(330);
        schedulePage.UpdateLayout(); pump();
        schedulePage.RequestTaskLocate(linkedId); pump();
        ((ScrollViewer)schedulePage.FindName("InspectorTaskInfoScroll")).ScrollToEnd(); pump();
        ((ScrollViewer)rollingPage.FindName("RollingPageScroll")).ScrollToTop();
        window.WindowState = WindowState.Maximized; nav.SelectedIndex = 1; pump();
        capture(window, Path.Combine(output, "ui04b-schedule-linked-context.png"));
        window.NavigateToRollingTask(target.Id); pump();
        capture(window, Path.Combine(output, "ui04b-lookahead-linked-context.png"));
    }

    private static Button? FindButton(ItemsControl list, object item)
    {
        list.UpdateLayout();
        return list.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject container ? FindButton(container) : null;
    }

    private static Button? FindButton(DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is Button button) return button;
            if (FindButton(child) is { } match) return match;
        }
        return null;
    }

    private static IReadOnlyList<Button> FindButtons(DependencyObject root)
    {
        var buttons = new List<Button>();
        void Visit(DependencyObject node)
        {
            if (node is Button button) buttons.Add(button);
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); index++) Visit(System.Windows.Media.VisualTreeHelper.GetChild(node, index));
        }
        Visit(root);
        return buttons;
    }

    private static void Invoke(Button button)
    {
        if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException("Expected UI-04B navigation button is not available.");
        var peer = UIElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
        (peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider ?? throw new InvalidOperationException("Button does not expose Invoke.")).Invoke();
    }

    private sealed class OneTaskRollingReader(RollingPlanTask task) : IRollingPlanReader
    {
        public IReadOnlyList<RollingPlanTask> ReadTasks(Guid projectId) => [task];
    }
}
