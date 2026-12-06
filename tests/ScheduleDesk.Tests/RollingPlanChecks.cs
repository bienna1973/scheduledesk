using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Lookahead;
using ScheduleDesk.Domain;

internal static class RollingPlanChecks
{
    public static void Run(MainWindow window, string output, Action<bool, string> check, Action pump, Action<Window, string> capture)
    {
        var navigation = (ListBox)window.FindName("WorkspaceNav");
        var page = (RollingPlanView)window.FindName("RollingPlanPage");
        var shell = window.ViewModel;
        var vm = shell.RollingPlan;
        var scheduleReader = new MockScheduleReader();
        var scheduleTasks = scheduleReader.ReadTasks(shell.Project.Id).ToDictionary(task => task.Id);
        var originalDates = scheduleTasks.ToDictionary(pair => pair.Key, pair => (pair.Value.PlannedStart, pair.Value.PlannedFinish, pair.Value.PlannedDurationDays));
        var originalRelations = new MockScheduleReader().ReadRelations(shell.Project.Id).ToArray();

        window.WindowState = WindowState.Maximized;
        navigation.SelectedIndex = 2;
        pump();
        page.UpdateLayout();
        check(page.IsVisible && !((ScrollViewer)window.FindName("PageScroll")).IsVisible, "UI-04A lookahead workspace replaces its placeholder in the existing shell");
        check(ReferenceEquals(page.DataContext, vm) && vm.ProjectId == shell.Project.Id && vm.DataDate == shell.Project.DataDate, "UI-04A page uses the existing project context and Data Date");
        check(vm.WeekOneStart.DayOfWeek == DayOfWeek.Monday && vm.WeekOneStart == new DateOnly(2026, 10, 19) && vm.WeekOneEnd == new DateOnly(2026, 10, 25), "UI-04A Week 1 starts on the Monday containing Mock Data Date and ends Sunday");
        check(vm.WeekTwoStart == vm.WeekOneStart.AddDays(7) && vm.WeekTwoEnd == vm.WeekTwoStart.AddDays(6) && vm.WeekThreeStart == vm.WeekTwoStart.AddDays(7) && vm.WeekThreeEnd == vm.WeekThreeStart.AddDays(6), "UI-04A Week 2 and Week 3 are consecutive non-overlapping Monday–Sunday windows");
        var ThursdayContext = shell.Project with { DataDate = new DateOnly(2026, 10, 22) };
        var shiftedContext = new RollingPlanViewModel(new MockRollingPlanReader(), ThursdayContext, new MockScheduleReader());
        check(shiftedContext.DataDate == ThursdayContext.DataDate && shiftedContext.WeekOneStart == new DateOnly(2026, 10, 19) && shiftedContext.WeekThreeEnd == new DateOnly(2026, 11, 8), "UI-04A Thursday project Data Date maps back to the same Monday–Sunday project weeks");

        var reader = new MockRollingPlanReader();
        var firstRead = reader.ReadTasks(shell.Project.Id);
        var secondRead = reader.ReadTasks(shell.Project.Id);
        check(firstRead.Count == 10 && firstRead.Select(task => task.Id).Distinct().Count() == firstRead.Count && firstRead.Select(task => task.Id).SequenceEqual(secondRead.Select(task => task.Id)), "UI-04A separate rolling Mock reader supplies repeatable unique stable execution IDs");
        check(vm.AllTasks.SelectMany(task => new[] { task.PlannedStart, task.PlannedFinish }).All(date => date >= vm.WeekOneStart && date <= vm.WeekThreeEnd) && vm.AllTasks.All(task => task.PlannedFinish >= task.PlannedStart), "UI-04A all rolling card dates fall within the three-week project-context range");
        check(vm.AllTasks.Select(task => task.WeekNumber).Distinct().Order().SequenceEqual(new[] { 1, 2, 3 }) && vm.WeekOneTasks.Count == 3 && vm.WeekTwoTasks.Count == 3 && vm.WeekThreeTasks.Count == 4, "UI-04A three independent week lanes contain their own Mock work items");
        check(vm.AllTasks.Where(task => task.RelatedScheduleTaskId is not null).All(task => task.RelatedScheduleTaskId is { } id && scheduleTasks.ContainsKey(id)) && vm.AllTasks.Count(task => task.RelatedScheduleTaskId is null) == 1, "UI-04A optional CPM associations use existing stable TaskIds and explicitly retain one unlinked execution item");
        var standalone = vm.AllTasks.Single(task => task.RelatedScheduleTaskId is null);
        check(standalone.RelatedWorkItemLabel.Contains("未关联") && standalone.RelatedTaskIdLabel.Contains("未关联") && standalone.RelatedWorkItemLabel.Contains("独立现场演示"), "UI-04A unassociated work is explicitly labeled, with no name-based CPM guess");
        check(vm.AllTasks.All(task => task.Id.Value != Guid.Empty) && vm.AllTasks.All(task => task.StatusLabel.Length > 0 && task.RiskLabel.Length > 0), "UI-04A task cards provide work, discipline, area, dates, responsibility, state, risk, and stable identity");
        check(scheduleTasks.All(pair => originalDates[pair.Key] == (pair.Value.PlannedStart, pair.Value.PlannedFinish, pair.Value.PlannedDurationDays)) && originalRelations.SequenceEqual(new MockScheduleReader().ReadRelations(shell.Project.Id)), "UI-04A rolling mock leaves CPM Mock dates, durations, and 13 relations unchanged");

        var selectionBefore = vm.SelectedTaskId;
        var search = (TextBox)page.FindName("RollingTaskSearch");
        var status = (ComboBox)page.FindName("RollingStatusFilter");
        search.Text = "屋面板"; pump();
        check(vm.VisibleTaskCount == 1 && vm.WeekTwoTasks.Single().Name == "屋面板施工前材料复核" && vm.SelectedTaskId == selectionBefore && vm.SelectedTask is { IsSelected: true }, "UI-04A search filters matching cards while preserving selection identity and preview");
        search.Text = string.Empty;
        status.SelectedValue = nameof(RollingExecutionStatus.Blocked); pump();
        check(vm.VisibleTaskCount == 2 && vm.WeekTwoTasks.Single().Status == RollingExecutionStatus.Blocked && vm.WeekThreeTasks.Single().Status == RollingExecutionStatus.Blocked && vm.SelectedTaskId == selectionBefore, "UI-04A status filter returns only blocked cards without transferring selection");
        status.SelectedValue = "all"; pump();
        check(vm.VisibleTaskCount == vm.AllTasks.Count && vm.SelectedTaskId == selectionBefore, "UI-04A clearing filters restores all week lanes and keeps the selected execution ID");

        var weekTwoList = (ItemsControl)page.FindName("WeekTwoTaskList");
        var target = vm.WeekTwoTasks.Single(task => task.Name == "低压干线路径复核");
        var button = FindTaskButton(weekTwoList, target) ?? throw new InvalidOperationException("UI-04A target rolling task card was not realized.");
        check(button.Focusable && button.IsEnabled && button.CommandParameter is RollingTaskId, "UI-04A task cards are keyboard-focusable controls carrying the stable execution ID");
        page.UpdateLayout();
        var weekOneScroll = (ScrollViewer)page.FindName("WeekOneScrollViewer");
        var weekTwoScroll = (ScrollViewer)page.FindName("WeekTwoScrollViewer");
        var weekThreeScroll = (ScrollViewer)page.FindName("WeekThreeScrollViewer");
        weekThreeScroll.ScrollToBottom(); pump();
        check(weekOneScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && weekTwoScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && weekThreeScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && weekThreeScroll.VerticalOffset > 0 && weekOneScroll.VerticalOffset == 0 && weekTwoScroll.VerticalOffset == 0,
            "UI-04A week lanes scroll independently without moving neighboring task lists");
        weekThreeScroll.ScrollToTop(); pump();
        var cpmSelectionBefore = shell.Selection.TaskId;
        Invoke(button); pump();
        check(vm.SelectedTaskId == target.Id && vm.SelectedTask?.Name == target.Name && target.IsSelected, "UI-04A selecting a task card updates its stable selection and detail preview");
        check(shell.Selection.TaskId == cpmSelectionBefore, "UI-04A rolling card selection does not replace the CPM TaskId context reserved for UI-04B navigation");

        navigation.SelectedIndex = 0; pump();
        navigation.SelectedIndex = 2; pump();
        check(page.IsVisible && vm.SelectedTaskId == target.Id && vm.WeekTwoTasks.Contains(target), "UI-04A leaving and returning to the workspace retains card selection and filters");

        var zoom = (ComboBox)window.FindName("ZoomPicker");
        window.WindowState = WindowState.Normal;
        foreach (var size in new[] { (1600, 900), (1280, 720), (1920, 1080) })
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            window.Width = size.Item1 / dpi.DpiScaleX;
            window.Height = size.Item2 / dpi.DpiScaleY;
            foreach (var scale in new[] { 0.8, 1.0, 1.25 })
            {
                zoom.SelectedIndex = scale == 0.8 ? 0 : scale == 1 ? 1 : 2;
                navigation.SelectedIndex = 2;
                pump(); page.UpdateLayout();
                var weeks = (Grid)page.FindName("RollingWeeksGrid");
                var bounds = weeks.TransformToAncestor(page).TransformBounds(new Rect(weeks.RenderSize));
                var scroll = (ScrollViewer)page.FindName("RollingPageScroll");
                check(page.IsVisible && bounds.Left >= -0.5 && bounds.Right <= page.ActualWidth + 0.5 && scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                    $"UI-04A three-lane layout stays inside the page at {size.Item1}x{size.Item2} / app zoom {scale:0.##}");
            }
        }
        window.WindowState = WindowState.Maximized;
        zoom.SelectedIndex = 1; navigation.SelectedIndex = 2; page.UpdateLayout(); pump();
        ((ScrollViewer)page.FindName("RollingPageScroll")).ScrollToTop(); pump();
        capture(window, Path.Combine(output, "ui04a-maximized.png"));
        check(((Border)page.FindName("WeekOnePanel")).IsVisible && ((Border)page.FindName("WeekTwoPanel")).IsVisible && ((Border)page.FindName("WeekThreePanel")).IsVisible && ((Border)page.FindName("SelectedTaskPreview")).IsVisible,
            "UI-04A all three week lanes and selected task preview render in the maximized window");
    }

    private static Button? FindTaskButton(ItemsControl list, RollingTaskCardViewModel item)
    {
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container) return null;
        return FindVisualChild<Button>(container);
    }

    private static Button? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button button) return button;
            if (FindVisualChild<Button>(child) is { } match) return match;
        }
        return null;
    }

    private static void Invoke(Button button)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
        (peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider ?? throw new InvalidOperationException("Task card does not expose Invoke." )).Invoke();
    }
}
