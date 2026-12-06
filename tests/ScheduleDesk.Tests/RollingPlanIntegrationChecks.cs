using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Domain;
using System.Windows;
using System.Windows.Controls;

internal static class RollingPlanIntegrationChecks
{
    public static void Run(MainWindow window, Action<bool, string> check, Action pump)
    {
        var project = window.ViewModel.Project;
        var tasks = Enumerable.Range(1, 60).Select(index =>
        {
            var id = new RollingTaskId(Guid.Parse($"d4000000-0000-4000-8000-{index:X12}"));
            var week = (index - 1) % 3 + 1;
            return new RollingPlanTask(id, week, index % 7, index % 7, $"独立夹具任务-{index:00}", "集成测试", $"区域-{index % 5}", $"责任组-{index % 4}",
                index % 2 == 0 ? RollingExecutionStatus.InProgress : RollingExecutionStatus.Blocked, RollingRiskLevel.Attention, "Synthetic fixture only.", null);
        }).ToArray();
        var constraints = tasks.SelectMany((task, taskIndex) => Enumerable.Range(1, 3).Select(sequence => new RollingConstraint(
            new ConstraintId(Guid.Parse($"d4100000-0000-4000-8000-{(taskIndex * 3 + sequence):X12}")), task.Id,
            (RollingConstraintCategory)((taskIndex + sequence) % Enum.GetValues<RollingConstraintCategory>().Length),
            $"夹具条件-{taskIndex + 1}-{sequence}", sequence < 3, sequence == 1 ? RollingConstraintStatus.Unverified : sequence == 2 ? RollingConstraintStatus.Issue : RollingConstraintStatus.NotApplicable,
            task.ResponsibleParty, project.DataDate.AddDays(taskIndex % 21), null, null, null, "仅用于UI-04D独立测试夹具。", null, null, null, false))).ToArray();
        var commitments = tasks.Where(task => task.WeekNumber == 1).Select((task, index) => new RollingTaskCommitment(
            new CommitmentId(Guid.Parse($"d4200000-0000-4000-8000-{index + 1:X12}")), task.Id, task.ResponsibleParty, "夹具负责人", project.DataDate.AddDays(index),
            100, 10, "单位", "夹具承诺", null, null, null, "无主计划关联（独立夹具）")).ToArray();
        var reports = commitments.SelectMany((commitment, index) => Enumerable.Range(1, 2).Select(sequence => new RollingProgressReport(
            new ProgressReportId(Guid.Parse($"d4300000-0000-4000-8000-{(index * 2 + sequence):X12}")), commitment.RollingTaskId, null,
            project.DataDate.AddDays(index), project.DataDate.AddDays(index).ToDateTime(TimeOnly.FromTimeSpan(TimeSpan.FromHours(sequence))).ToUniversalTime(),
            sequence, sequence * 2, "单位", sequence * 5, ProgressPercentSource.ManualReported, "独立夹具", "Synthetic fixture only.", null, "夹具负责人", null,
            sequence == 1 ? ProgressReportStatus.Draft : ProgressReportStatus.Submitted, null, null, true))).ToArray();

        var vm = new RollingPlanViewModel(new FixedTaskReader(tasks), project, new MockScheduleReader(), new FixedConstraintReader(constraints),
            new FixedCommitmentReader(commitments), new FixedProgressReader(reports));
        check(vm.AllTasks.Count == 60 && vm.AllTasks.Select(task => task.Id).Distinct().Count() == 60, "UI-04D independent fixture contains 60 uniquely identified tasks");
        check(vm.AllConstraints.Count == 180 && vm.AllConstraints.Select(row => row.Id).Distinct().Count() == 180, "UI-04D independent fixture contains 180 uniquely identified constraints");
        check(vm.AllProgressReports.Count == 40 && vm.AllProgressReports.Select(row => row.Id).Distinct().Count() == 40, "UI-04D independent fixture contains 40 uniquely identified progress reports");

        var target = vm.AllTasks.Single(task => task.Id == tasks[37].Id);
        check(vm.SelectTask(target.Id) && vm.SelectedTaskId == target.Id, "Large fixture selection resolves by stable RollingTaskId");
        check(vm.SelectedTaskConstraints.Count == 3 && vm.SelectedTaskConstraints.All(row => row.RollingTaskId == target.Id), "Large fixture constraints remain attached to the selected task");
        check(vm.SelectedTaskProgressReports.Count == 0, "Tasks without reports do not inherit another task's history");
        vm.SearchText = target.Name;
        check(vm.VisibleTaskCount == 1 && vm.IsSelectedTaskVisible && vm.SelectedTaskId == target.Id, "Search retains selected identity and isolates its matching card");
        vm.SearchText = string.Empty;
        vm.StatusFilterKey = target.Status == RollingExecutionStatus.InProgress ? RollingExecutionStatus.Blocked.ToString() : RollingExecutionStatus.InProgress.ToString();
        var hiddenSelection = vm.SelectedTaskId;
        check(!vm.IsSelectedTaskVisible && vm.SelectedTaskId == hiddenSelection, "Status filtering hides a selected card without transferring or clearing its identity");
        var replacement = vm.AllTasks.First(task => task.Status == RollingExecutionStatus.InProgress);
        vm.SelectTask(replacement.Id);
        check(vm.SelectedTaskId == replacement.Id && vm.SelectedTaskConstraints.All(row => row.RollingTaskId == replacement.Id), "Selection after filtering resolves to the chosen stable identity and matching constraints");
        check(vm.WeekOneTasks.Concat(vm.WeekTwoTasks).Concat(vm.WeekThreeTasks).Select(task => task.Id).Distinct().Count() == vm.VisibleTaskCount,
            "Filtering preserves unique task membership across all three week collections");

        window.WindowState = WindowState.Maximized;
        window.ViewModel.Navigate(window.ViewModel.Workspaces.Single(workspace => workspace.Key == "lookahead"));
        pump();
        var page = (FrameworkElement)window.FindName("RollingPlanPage");
        var originalContext = page.DataContext;
        try
        {
            page.DataContext = vm;
            pump(); page.UpdateLayout();
            var weekOne = (ScrollViewer)page.FindName("WeekOneScrollViewer");
            var weekTwo = (ScrollViewer)page.FindName("WeekTwoScrollViewer");
            var weekThree = (ScrollViewer)page.FindName("WeekThreeScrollViewer");
            weekOne.ScrollToVerticalOffset(weekOne.ScrollableHeight); pump(); page.UpdateLayout();
            check(weekOne.VerticalOffset > 0 && weekTwo.VerticalOffset == 0 && weekThree.VerticalOffset == 0,
                "Large independent fixture scrolls Week 1 without moving Week 2 or Week 3");
            weekTwo.ScrollToVerticalOffset(weekTwo.ScrollableHeight); pump(); page.UpdateLayout();
            check(weekTwo.VerticalOffset > 0 && weekOne.VerticalOffset > 0 && weekThree.VerticalOffset == 0,
                "Large independent fixture retains each week lane's scroll offset independently");
            weekThree.ScrollToVerticalOffset(weekThree.ScrollableHeight); pump(); page.UpdateLayout();
            check(weekThree.VerticalOffset > 0 && vm.SelectedTaskId == replacement.Id,
                "Week 3 scrolling preserves the selected RollingTaskId in the large fixture");
        }
        finally
        {
            page.DataContext = originalContext;
            pump(); page.UpdateLayout();
        }
    }

    private sealed class FixedTaskReader(IReadOnlyList<RollingPlanTask> tasks) : IRollingPlanReader
    {
        public IReadOnlyList<RollingPlanTask> ReadTasks(Guid projectId) => tasks;
    }
    private sealed class FixedConstraintReader(IReadOnlyList<RollingConstraint> rows) : IRollingConstraintReader
    {
        public IReadOnlyList<RollingConstraint> ReadConstraints(Guid projectId) => rows;
    }
    private sealed class FixedCommitmentReader(IReadOnlyList<RollingTaskCommitment> rows) : IRollingCommitmentReader
    {
        public IReadOnlyList<RollingTaskCommitment> ReadCommitments(Guid projectId) => rows;
    }
    private sealed class FixedProgressReader(IReadOnlyList<RollingProgressReport> rows) : IRollingProgressReportReader
    {
        public IReadOnlyList<RollingProgressReport> ReadReports(Guid projectId) => rows;
    }
}
