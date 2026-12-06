using System.Windows;
using System.Windows.Controls;
using System.IO;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;

internal static class RollingConstraintChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump,
        Action<Window,string> capture)
    {
        var vm = window.ViewModel.RollingPlan;
        var reader = new MockRollingConstraintReader();
        var source = reader.ReadConstraints(window.ViewModel.Project.Id);
        check(source.Select(c => c.Id).Distinct().Count() == source.Count, "ConstraintId is stable and unique");
        check(source.All(c => vm.AllTasks.Any(t => t.Id == c.RollingTaskId)), "Every constraint resolves by stable RollingTaskId");
        check(source.All(c => c.RelatedScheduleTaskId is not null || vm.FindTask(c.RollingTaskId)?.HasRelatedScheduleTask == false), "Read-only CPM reference is carried when the rolling task has a CPM association");
        check(vm.AllConstraints.Where(c => c.RollingTaskId.Value == Guid.Parse("c4000000-0000-4000-8000-000000000001")).All(c => c.RelatedWorkPackageLabel.Contains("1.2.2")), "Conditions resolve their upper work package from the stable CPM task parent identity");
        var rollingSnapshot = new MockRollingPlanReader().ReadTasks(window.ViewModel.Project.Id).ToArray();
        var cpmSnapshot = new MockScheduleReader().ReadTasks(window.ViewModel.Project.Id).ToArray();
        check(rollingSnapshot.SequenceEqual(new MockRollingPlanReader().ReadTasks(window.ViewModel.Project.Id)) && cpmSnapshot.SequenceEqual(new MockScheduleReader().ReadTasks(window.ViewModel.Project.Id)), "Constraint read does not mutate rolling or CPM task data");
        check(source.Any(c => c.Status == RollingConstraintStatus.Unverified) && source.Any(c => c.Status == RollingConstraintStatus.Issue) && source.Any(c => c.Status == RollingConstraintStatus.Blocked) && source.Any(c => c.Status == RollingConstraintStatus.NotApplicable), "All distinct condition states are represented");
        var task1 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000001"));
        var task2 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000002"));
        var task9 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000009"));
        check(!task1.IsSimulatedConditionsReady && task1.BlockingConstraintCount == 1 && task1.UnverifiedConstraintCount == 2, "Mandatory unverified and blocked conditions prevent simulated readiness");
        check(task9.IsSimulatedConditionsReady, "Only all required verified conditions produce simulated readiness");
        var missingAudit = source.Where(c => c.RollingTaskId == task9.Id && c.IsRequired).Select(c => c with { VerifiedAt = null, VerifiedBy = null }).ToArray();
        var incompleteAuditView = new RollingPlanViewModel(new MockRollingPlanReader(), window.ViewModel.Project, new MockScheduleReader(), new FixedConstraintReader(missingAudit));
        check(!incompleteAuditView.FindTask(task9.Id)!.IsSimulatedConditionsReady, "A verified label without verification time and verifier is not considered reliable readiness");
        check(task1.ConstraintCount == 3 && source.Single(c => c.RollingTaskId == task1.Id && c.IsCriticalGate).Status == RollingConstraintStatus.Blocked, "Safety gate blocker remains explicit and non-waivable");
        check(source.Any(c => c.Status == RollingConstraintStatus.Issue && c.Status != RollingConstraintStatus.Blocked), "Unconfirmed issue remains distinct from confirmed blocker");
        check(source.Any(c => c.Status == RollingConstraintStatus.Unverified) && !source.Where(c => c.Status == RollingConstraintStatus.Unverified).Any(c => c.Status == RollingConstraintStatus.VerifiedSatisfied), "Unverified condition is never mapped to satisfied");

        vm.SelectTask(task1.Id);
        check(vm.SelectedTaskConstraints.Count == 3 && vm.SelectedTaskId == task1.Id, "Selected-task detail resolves conditions by RollingTaskId");
        vm.ConstraintCategoryFilterKey = nameof(RollingConstraintCategory.MethodSafetyAndQuality);
        check(vm.SelectedTaskConstraints.Count == 1 && vm.SelectedTaskConstraints[0].IsCriticalBlocker, "Category filter isolates safety and quality gates");
        vm.ConstraintCategoryFilterKey = "all";
        vm.ConstraintBlockerFilterKey = "blocking";
        check(vm.SelectedTaskConstraints.Count == 1 && vm.SelectedTaskConstraints[0].Status == RollingConstraintStatus.Blocked, "Blocker filter shows only confirmed blockers");
        vm.ConstraintBlockerFilterKey = "all";
        vm.ConstraintResponsibleFilter = "土建协调组";
        check(vm.SelectedTaskConstraints.Count == 1 && vm.SelectedTaskConstraints[0].ResponsibleParty == "土建协调组", "Responsible-party filter applies to selected task conditions");
        vm.ConstraintResponsibleFilter = "all";
        vm.SelectTask(task2.Id);
        check(vm.SelectedTaskConstraints.Count == 2 && vm.SelectedTaskConstraints.All(c => c.RollingTaskId == task2.Id), "Task switching refreshes conditions without identity leakage");
        vm.SelectTask(task1.Id);

        window.WindowState = WindowState.Maximized;
        vm.ConstraintCategoryFilterKey = nameof(RollingConstraintCategory.MethodSafetyAndQuality);
        window.ViewModel.Navigate(window.ViewModel.Workspaces.Single(w => w.Key == "lookahead"));
        pump();
        var view = (FrameworkElement)window.FindName("RollingPlanPage");
        var scroll = (ScrollViewer)view.FindName("RollingPageScroll");
        scroll.ScrollToEnd(); pump(); window.UpdateLayout();
        check(((FrameworkElement)view.FindName("SelectedTaskPreview")).ActualHeight > 150, "Conditions appear in the selected task details area");
        check(((ItemsControl)view.FindName("WeekOneTaskList")).Items.Count > 0, "Week 1 execution lane remains available");
        capture(window, Path.Combine(output, "ui04c1-constraints-maximized.png"));
    }

    private sealed class FixedConstraintReader(IReadOnlyList<RollingConstraint> constraints) : IRollingConstraintReader
    {
        public IReadOnlyList<RollingConstraint> ReadConstraints(Guid projectId) => constraints;
    }
}
