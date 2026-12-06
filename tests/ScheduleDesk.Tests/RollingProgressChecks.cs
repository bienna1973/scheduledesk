using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Domain;

internal static class RollingProgressChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump,
        Action<Window,string> capture)
    {
        var shell = window.ViewModel;
        var vm = shell.RollingPlan;
        var projectId = shell.Project.Id;
        var commitments = new MockRollingCommitmentReader().ReadCommitments(projectId);
        var reportReader = new MockRollingProgressReportReader();
        var reports = reportReader.ReadReports(projectId);
        var task1 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000001"));
        var task2 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000002"));
        var task3 = vm.AllTasks.Single(t => t.Id.Value == Guid.Parse("c4000000-0000-4000-8000-000000000003"));

        check(commitments.Select(c => c.Id).Distinct().Count() == commitments.Count, "Week 1 commitments have unique stable CommitmentIds");
        check(commitments.All(c => vm.FindTask(c.RollingTaskId)?.WeekNumber == 1), "Commitments reference only Week 1 RollingTaskIds");
        check(commitments.All(c => c.PlannedQuantity > 0 && c.WeeklyCommitmentQuantity >= 0 && !string.IsNullOrWhiteSpace(c.Unit)), "Commitments carry planned quantity, weekly target, and unit");
        check(commitments.All(c => c.RelatedScheduleTaskId is not null && c.RelatedWorkPackageTaskId is not null && !string.IsNullOrWhiteSpace(c.RelatedWorkPackageLabel)), "Commitment CPM activity and parent work-package references resolve by stable IDs");
        check(reports.Select(r => r.Id).Distinct().Count() == reports.Count && reports.All(r => vm.FindTask(r.RollingTaskId) is not null), "ProgressReportIds are stable, unique, and task-linked");
        check(Enum.GetValues<ProgressReportStatus>().All(status => reports.Any(r => r.Status == status)), "Mock history distinguishes draft, submitted, verified, confirmed, and frozen states");
        check(reports.Any(r => r.ActualWorkDate != DateOnly.FromDateTime(r.ReportedAt.DateTime)), "Actual-work date and report timestamp can carry distinct dates");
        check(reports.All(r => r.PercentSource == ProgressPercentSource.QuantityBased && r.PercentConfidence.Contains("Mock")), "Mock percent records expose quantity source and limited confidence");
        check(reports.Any(r => r.Status == ProgressReportStatus.Draft && r.StatusRecordedAt is null), "Missing historical status time is represented explicitly");

        var selectedCommitment = commitments.Single(c => c.RollingTaskId == task1.Id);
        var invalid = new TemporaryProgressEntryViewModel(selectedCommitment)
        {
            ActualWorkDate = "2026-10-23", ReportDate = "2026-10-22", DailyQuantity = "2", CumulativeQuantity = "2", CompletionPercent = "10"
        };
        check(invalid.HasValidationErrors && invalid.ValidationLabel.Contains("不能晚于填报日期"), "Actual-work date cannot be later than report date");
        invalid.ReportDate = "2026-10-23"; invalid.DailyQuantity = "-1";
        check(invalid.HasValidationErrors && invalid.ValidationLabel.Contains("非负数"), "Negative quantity is rejected");
        invalid.DailyQuantity = "6"; invalid.CumulativeQuantity = "5";
        check(invalid.HasValidationErrors && invalid.ValidationLabel.Contains("累计工程量不得小于当日"), "Cumulative quantity cannot be below daily quantity");
        invalid.DailyQuantity = "5"; invalid.CumulativeQuantity = "41";
        check(invalid.HasValidationErrors && invalid.ValidationLabel.Contains("超过计划总量"), "Cumulative quantity above planned scope is rejected");
        invalid.CumulativeQuantity = "20"; invalid.CompletionPercent = "100.1";
        check(invalid.HasValidationErrors && invalid.ValidationLabel.Contains("0–100%"), "Percent above 100 is rejected");
        invalid.CompletionPercent = "37";
        check(!invalid.HasValidationErrors && invalid.PercentProvenanceLabel.Contains("工期完成率"), "Valid manual percent remains distinct from quantity and duration progress");
        invalid.SaveDraft(); var draftId = invalid.ProgressReportId;
        check(invalid.StatusLabel.Contains("临时草稿") && draftId.Value != Guid.Empty, "Draft has a stable session-only ID and remains an in-memory draft");
        invalid.SaveDraft(); check(invalid.ProgressReportId == draftId, "Repeated draft action retains one temporary report identity instead of duplicating input");
        check(invalid.SimulateSubmit() && invalid.StatusLabel.Contains("未持久化"), "Validated temporary entry can be simulated as submitted without persistence");

        var rollingBefore = new MockRollingPlanReader().ReadTasks(projectId).ToArray();
        var scheduleReader = new MockScheduleReader();
        var scheduleBefore = scheduleReader.ReadTasks(projectId).ToArray();
        var relationsBefore = scheduleReader.ReadRelations(projectId).ToArray();
        vm.SelectTask(task1.Id);
        var conflict = vm.SelectedExecutionConflict!;
        check(conflict.HasConflict && conflict.SeverityLabel == "待核实的状态冲突", "Executing task with a required blocked condition is flagged as an unverified conflict");
        check(conflict.BlockingConditions.Any(c => c.Name == "起重作业许可与安全条件"), "Conflict identifies the exact blocking safety condition");
        check(conflict.BlockingConditions.Any(c => c.StatusTimeEvidenceLabel == "条件状态时间线未录入") && conflict.AssessmentLabel.Contains("不推断某日发生违规"), "Missing status history avoids unsupported historical or violation claims");
        check(task1.Status == RollingExecutionStatus.InProgress && !task1.IsSimulatedConditionsReady, "Conflict preserves the original executing state and does not mark conditions ready");
        check(vm.SelectedTaskConstraints.Any(c => c.Status == RollingConstraintStatus.Blocked), "Conflict detection leaves original constraint records unchanged");
        check(vm.SelectedTaskProgressReports.Select(r => r.Id).Distinct().Count() == vm.SelectedTaskProgressReports.Count && vm.SelectedTaskProgressReports.All(r => r.RollingTaskId == task1.Id), "Selected task feedback history resolves by RollingTaskId");
        check(vm.SelectedTaskProgressReports.Any(r => r.ActualWorkDate != DateOnly.FromDateTime(r.ReportedAt.DateTime)), "History displays distinct construction and reporting dates");

        var entry = vm.TemporaryProgressEntry!;
        check(entry.RollingTaskId == task1.Id && entry.ProgressReportId.Value != Guid.Empty, "Temporary entry owns an independent stable session ProgressReportId");
        entry.ActualWorkDate = "2026-10-22"; entry.ReportDate = "2026-10-23"; entry.DailyQuantity = "4"; entry.CumulativeQuantity = "20"; entry.CompletionPercent = "37";
        entry.Reporter = "现场负责人（临时）"; entry.WorkDescription = "完成一个施工分区的安装。"; entry.VarianceReason = "剩余区段等待作业面移交。"; entry.EvidenceReference = "LOCAL-REF-DEMO";
        vm.SelectedDetailTabIndex = 1;
        window.WindowState = WindowState.Maximized;
        shell.Navigate(shell.Workspaces.Single(w => w.Key == "lookahead"));
        pump();
        var view = (FrameworkElement)window.FindName("RollingPlanPage");
        ((TextBox)view.FindName("ProgressActualWorkDate")).Text = "2026-10-22";
        ((TextBox)view.FindName("ProgressReportDate")).Text = "2026-10-23";
        ((TextBox)view.FindName("ProgressDailyQuantity")).Text = "4";
        ((TextBox)view.FindName("ProgressCumulativeQuantity")).Text = "20";
        ((TextBox)view.FindName("ProgressPercent")).Text = "37";
        ((TextBox)view.FindName("ProgressReporter")).Text = "现场负责人（临时）";
        ((TextBox)view.FindName("ProgressDescription")).Text = "完成一个施工分区的安装。";
        ((TextBox)view.FindName("ProgressVarianceReason")).Text = "剩余区段等待作业面移交。";
        ((TextBox)view.FindName("ProgressEvidenceReference")).Text = "LOCAL-REF-DEMO";
        pump();
        check(!vm.TemporaryProgressEntry!.HasValidationErrors, "Native WPF input bindings pass the temporary form checks");
        check(vm.TemporaryProgressEntry.PercentProvenanceLabel.Contains("人工填报来源"), "Temporary completion percent is labeled as manual and unverified");
        vm.SaveTemporaryProgressDraftCommand.Execute(null);
        check(vm.TemporaryProgressEntry.StatusLabel.Contains("当前窗口内存"), "Save draft action only changes current-window transient state");
        vm.SimulateProgressSubmitCommand.Execute(null);
        check(vm.TemporaryProgressEntry.StatusLabel.Contains("未持久化"), "Simulated submit does not persist or imply formal approval");
        check(reportReader.ReadReports(projectId).Count == reports.Count && vm.AllProgressReports.Count == reports.Count, "Temporary draft and submit never enter the Mock reader or shared report history");

        var temporaryId = vm.TemporaryProgressEntry.ProgressReportId;
        vm.SelectTask(task2.Id);
        check(vm.SelectedTaskCommitment?.RollingTaskId == task2.Id && vm.TemporaryProgressEntry?.RollingTaskId == task2.Id, "Selecting another Week 1 task changes commitment and entry context");
        vm.SelectTask(task3.Id);
        check(vm.SelectedTaskProgressReports.All(r => r.RollingTaskId == task3.Id), "Changing task refreshes report history without identity transfer");
        vm.SelectTask(task1.Id);
        check(vm.TemporaryProgressEntry?.ProgressReportId == temporaryId && vm.TemporaryProgressEntry.StatusLabel.Contains("未持久化"), "Returning to a task preserves only its in-memory entry state");
        vm.SelectTask(vm.AllTasks.First(t => t.WeekNumber == 2).Id);
        check(vm.SelectedTaskCommitment is null && vm.TemporaryProgressEntry is null && vm.SelectedTaskExecutionNotice.Contains("Week 2"), "Week 2 remains a preparation view without forced actual-progress entry");
        vm.SelectTask(task1.Id);

        check(rollingBefore.SequenceEqual(new MockRollingPlanReader().ReadTasks(projectId)), "Temporary feedback leaves all rolling-task Mock values unchanged");
        check(scheduleBefore.SequenceEqual(scheduleReader.ReadTasks(projectId)) && relationsBefore.SequenceEqual(scheduleReader.ReadRelations(projectId)), "Temporary feedback leaves CPM task dates, completion, and relations unchanged");
        check(shell.Schedule.AllRows.All(r => r.PercentComplete == scheduleBefore.Single(s => s.Id == r.TaskId).PercentComplete), "Field progress does not update CPM completion percent");

        var pageScroll = (ScrollViewer)view.FindName("RollingPageScroll");
        vm.SelectedDetailTabIndex = 1; pump(); pageScroll.ScrollToEnd(); pump(); window.UpdateLayout();
        check(((TabControl)view.FindName("SelectedTaskDetailsTabs")).SelectedIndex == 1 && ((DataGrid)view.FindName("ProgressReportHistoryGrid")).Items.Count == 3, "Actual execution tab displays Week 1 commitment, quantity table, and report history");
        var detailTabs = (TabControl)view.FindName("SelectedTaskDetailsTabs");
        var mainPlanButton = (Button)view.FindName("SelectedTaskMainPlanButton");
        check(mainPlanButton.Content is TextBlock actionLabel && actionLabel.Foreground == Brushes.White, "Main-plan action label keeps explicit high-contrast white text on its dark surface");
        var actionButton = (Button)view.FindName("SimulateProgressSubmitButton");
        var actionButtonLabel = (TextBlock)actionButton.Content;
        actionButton.ApplyTemplate(); pump();
        var actionStyle = (Style)view.Resources["RollingLinkButton"];
        var actionTemplate = (ControlTemplate)actionStyle.Setters.OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value;
        var hoverTrigger = actionTemplate.Triggers.OfType<Trigger>().Single(trigger => trigger.Property == UIElement.IsMouseOverProperty);
        var pressedTrigger = actionTemplate.Triggers.OfType<Trigger>().Single(trigger => trigger.Property == ButtonBase.IsPressedProperty);
        check(hoverTrigger.Setters.Cast<Setter>().Any(setter => setter.Value is System.Windows.DynamicResourceExtension resource && Equals(resource.ResourceKey, "Ux13ActionHoverSurface")) &&
              pressedTrigger.Setters.Cast<Setter>().Any(setter => setter.Value is System.Windows.DynamicResourceExtension resource && Equals(resource.ResourceKey, "Ux13ActionPressedSurface")),
            "Action button hover and pressed states use centralized UX tokens");
        foreach (var (surfaceKey, textKey, state) in new[]
        {
            ("Ux13ActionSurface", "Ux13Paper", "normal"),
            ("Ux13ActionHoverSurface", "Ux13Paper", "hover"),
            ("Ux13ActionPressedSurface", "Ux13Paper", "pressed"),
            ("Ux13ActionDisabledSurface", "Ux13ActionDisabledText", "disabled")
        })
            check(Contrast((SolidColorBrush)window.FindResource(textKey), (SolidColorBrush)window.FindResource(surfaceKey)) >= 4.5, $"Action button {state} state meets 4.5:1 text contrast");
        var actionBorder = (Border)actionTemplate.FindName("LinkBorder", actionButton);
        check(actionButton.IsEnabled && actionButton.Foreground == Brushes.White && actionButtonLabel.Foreground == Brushes.White && actionBorder.Background == window.FindResource("Ux13ActionSurface"), "Action button normal state and rendered label are readable on the centralized surface token");
        actionButton.IsEnabled = false; pump();
        check(actionBorder.Background == window.FindResource("Ux13ActionDisabledSurface") && actionButton.Foreground == window.FindResource("Ux13ActionDisabledText") && actionButtonLabel.Foreground == actionButton.Foreground && actionBorder.Opacity == 1,
            "Disabled action button uses readable light surface and dark text without whole-control opacity");
        actionButton.ClearValue(UIElement.IsEnabledProperty); pump();
        var detailSurface = (SolidColorBrush)window.FindResource("Ux13DetailSurface");
        check(detailSurface.Color == Color.FromRgb(241, 245, 247) && ((Border)view.FindName("SelectedTaskPreview")).Background == detailSurface, "UI-04C-2-R1 detail panel uses the approved light gray surface token");
        check(Enumerable.Range(0, 3).Select(i => (StackPanel)((TabItem)detailTabs.Items[i]).Content).All(content => content.Background == detailSurface), "UI-04C-2-R1 all three detail tabs use the same light content surface");
        check(((Border)view.FindName("CommitmentSummarySurface")).Background == window.FindResource("Ux13Paper") && ((Border)view.FindName("TemporaryProgressSurface")).Background == window.FindResource("Ux13Paper"), "UI-04C-2-R1 commitment and temporary form use white surfaces");
        check(((DataGrid)view.FindName("ProgressReportHistoryGrid")).Background == window.FindResource("Ux13Paper") && detailTabs.Resources[typeof(DataGridColumnHeader)] is Style, "UI-04C-2-R1 history table uses white rows and a shared muted header style");
        capture(window, Path.Combine(output, "ui04c2-execution-maximized.png"));
        vm.SelectedDetailTabIndex = 2; pump(); pageScroll.ScrollToEnd(); pump(); window.UpdateLayout();
        check(((FrameworkElement)view.FindName("ExecutionConflictAlert")).Visibility == Visibility.Visible, "Risk tab presents the current status conflict prominently");
        var conflictAlert = (Border)view.FindName("ExecutionConflictAlert");
        var alertText = (TextBlock)((StackPanel)conflictAlert.Child).Children[0];
        check(conflictAlert.Background == window.FindResource("Ux13DangerSurface") && alertText.Foreground == window.FindResource("Ux13DangerText"), "UI-04C-2-R1 conflict alert uses a light red surface and dark red text");
        check(((Border)view.FindName("ConditionFiltersSurface")).Background == window.FindResource("Ux13Mist"), "UI-04C-2-R1 condition filters use a muted light surface");
        capture(window, Path.Combine(output, "ui04c2-conflict-maximized.png"));

        window.Width = 1280; window.Height = 720; pump(); window.UpdateLayout();
        check(pageScroll.ExtentWidth <= pageScroll.ViewportWidth + 1, "Progress tabs and form avoid horizontal overflow at 1280x720");
        check(vm.SelectedTaskId == task1.Id && vm.TemporaryProgressEntry?.ProgressReportId == temporaryId, "Resize retains selected RollingTaskId and transient form identity");
    }

    private static double Contrast(SolidColorBrush foreground, SolidColorBrush background)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255d;
            return normalized <= .04045 ? normalized / 12.92 : Math.Pow((normalized + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        var first = Luminance(foreground.Color); var second = Luminance(background.Color);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
}
