using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public sealed class RollingTaskCardViewModel(RollingPlanTask task, DateOnly weekStart, ScheduleTask? relatedTask) : INotifyPropertyChanged
{
    private bool isSelected;
    private IReadOnlyList<RollingConstraintItemViewModel> constraints = [];
    public event PropertyChangedEventHandler? PropertyChanged;

    public RollingTaskId Id => task.Id;
    public string AutomationId => $"RollingTaskCard_{Id.Value:N}";
    public int WeekNumber => task.WeekNumber;
    public string Name => task.Name;
    public string Discipline => task.Discipline;
    public string Area => task.Area;
    public string ResponsibleParty => task.ResponsibleParty;
    public RollingExecutionStatus Status => task.Status;
    public RollingRiskLevel Risk => task.Risk;
    public string ConditionSummary => task.ConditionSummary;
    public TaskId? RelatedScheduleTaskId => task.RelatedScheduleTaskId;
    public bool HasRelatedScheduleTask => RelatedScheduleTaskId is not null && relatedTask is not null;
    public bool HasInvalidScheduleReference => RelatedScheduleTaskId is not null && relatedTask is null;
    public string RelatedWorkItemLabel => relatedTask is null
        ? RelatedScheduleTaskId is null ? "未关联主计划工作项 · 独立现场演示" : "关联主计划工作项不可用"
        : $"主计划 {relatedTask.WbsCode} · {relatedTask.Name}";
    public string RelatedTaskIdLabel => relatedTask is null ? "未关联 CPM TaskId" : $"CPM TaskId：{relatedTask.Id.Value:D}";
    public DateOnly PlannedStart => weekStart.AddDays(task.StartDayOffset);
    public DateOnly PlannedFinish => weekStart.AddDays(task.FinishDayOffset);
    public string PlannedRangeLabel => PlannedStart == PlannedFinish
        ? PlannedStart.ToString("yyyy.MM.dd", System.Globalization.CultureInfo.InvariantCulture)
        : $"{PlannedStart:yyyy.MM.dd} – {PlannedFinish:yyyy.MM.dd}";
    public string RollingTaskIdLabel => $"执行项 ID：{Id.Value:D}";
    public string StatusLabel => Status switch
    {
        RollingExecutionStatus.Ready => "准备就绪",
        RollingExecutionStatus.InProgress => "执行中 · Mock",
        RollingExecutionStatus.Blocked => "受阻 / 待协调",
        _ => "计划安排"
    };
    public string StatusKey => Status switch
    {
        RollingExecutionStatus.Ready => "ready",
        RollingExecutionStatus.InProgress => "inprogress",
        RollingExecutionStatus.Blocked => "blocked",
        _ => "planned"
    };
    public string RiskLabel => Risk switch
    {
        RollingRiskLevel.High => "重点风险",
        RollingRiskLevel.Attention => "需关注",
        _ => "常规"
    };
    public string RiskKey => Risk switch
    {
        RollingRiskLevel.High => "high",
        RollingRiskLevel.Attention => "attention",
        _ => "normal"
    };
    public string SearchableText => string.Join(' ', Name, Discipline, Area, ResponsibleParty, ConditionSummary, RelatedWorkItemLabel);
    public int ConstraintCount => constraints.Count;
    public int BlockingConstraintCount => constraints.Count(c => c.Status == RollingConstraintStatus.Blocked);
    public int UnverifiedConstraintCount => constraints.Count(c => c.IsRequired && !c.IsReliablySatisfied);
    public bool IsSimulatedConditionsReady => constraints.Any(c => c.IsRequired) && constraints.Where(c => c.IsRequired).All(c => c.IsReliablySatisfied);
    public bool HasCurrentStatusConflict => Status == RollingExecutionStatus.InProgress && constraints.Any(c => c.IsRequired && c.Status == RollingConstraintStatus.Blocked);
    public string ConstraintSummaryLabel => BlockingConstraintCount > 0 ? $"条件阻断 {BlockingConstraintCount} 项" :
        ConstraintCount == 0 ? "未配置条件" : IsSimulatedConditionsReady ? "模拟条件齐备" : $"待核验 / 处理 {UnverifiedConstraintCount} 项";
    public string ConstraintSummaryKey => BlockingConstraintCount > 0 ? "blocked" : IsSimulatedConditionsReady ? "ready" : "pending";

    internal void SetConstraints(IReadOnlyList<RollingConstraintItemViewModel> value)
    {
        constraints = value;
        Notify(nameof(ConstraintCount)); Notify(nameof(BlockingConstraintCount)); Notify(nameof(UnverifiedConstraintCount));
        Notify(nameof(IsSimulatedConditionsReady)); Notify(nameof(HasCurrentStatusConflict)); Notify(nameof(ConstraintSummaryLabel)); Notify(nameof(ConstraintSummaryKey));
    }

    public bool IsSelected
    {
        get => isSelected;
        set { if (isSelected == value) return; isSelected = value; Notify(); }
    }

    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class RollingPlanViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public Guid ProjectId { get; }
    public DateOnly DataDate { get; }
    public DateOnly WeekOneStart { get; }
    public DateOnly WeekOneEnd => WeekOneStart.AddDays(6);
    public DateOnly WeekTwoStart => WeekOneStart.AddDays(7);
    public DateOnly WeekTwoEnd => WeekOneStart.AddDays(13);
    public DateOnly WeekThreeStart => WeekOneStart.AddDays(14);
    public DateOnly WeekThreeEnd => WeekOneStart.AddDays(20);
    public string WeekOneRangeLabel => FormatWeek(WeekOneStart, WeekOneEnd);
    public string WeekTwoRangeLabel => FormatWeek(WeekTwoStart, WeekTwoEnd);
    public string WeekThreeRangeLabel => FormatWeek(WeekThreeStart, WeekThreeEnd);
    public IReadOnlyList<RollingTaskCardViewModel> AllTasks { get; }
    public ObservableCollection<RollingTaskCardViewModel> WeekOneTasks { get; } = [];
    public ObservableCollection<RollingTaskCardViewModel> WeekTwoTasks { get; } = [];
    public ObservableCollection<RollingTaskCardViewModel> WeekThreeTasks { get; } = [];
    public ICommand SelectTaskCommand { get; }
    public ICommand SaveTemporaryProgressDraftCommand { get; }
    public ICommand SimulateProgressSubmitCommand { get; }
    public ICommand ShowConditionsTabCommand { get; }

    private string searchText = string.Empty;
    private string statusFilterKey = "all";
    private RollingTaskCardViewModel? selectedTask;
    private readonly IReadOnlyList<RollingConstraintItemViewModel> allConstraints;
    private readonly IReadOnlyList<RollingTaskCommitment> allCommitments;
    private readonly IReadOnlyList<RollingProgressReportItemViewModel> allProgressReports;
    private readonly Dictionary<RollingTaskId, TemporaryProgressEntryViewModel> temporaryEntries = [];
    private string categoryFilterKey = "all";
    private string blockerFilterKey = "all";
    private string responsibleFilter = "all";
    private int selectedDetailTabIndex;
    public ObservableCollection<RollingConstraintItemViewModel> SelectedTaskConstraints { get; } = [];
    public ObservableCollection<RollingProgressReportItemViewModel> SelectedTaskProgressReports { get; } = [];
    public IReadOnlyList<RollingConstraintItemViewModel> AllConstraints => allConstraints;
    public IReadOnlyList<RollingProgressReportItemViewModel> AllProgressReports => allProgressReports;
    public IReadOnlyList<string> ConstraintResponsibles { get; }

    public RollingPlanViewModel(IRollingPlanReader reader, ProjectContext project, IScheduleReader scheduleReader, IRollingConstraintReader? constraintReader = null,
        IRollingCommitmentReader? commitmentReader = null, IRollingProgressReportReader? progressReader = null)
    {
        ProjectId = project.Id;
        DataDate = project.DataDate;
        WeekOneStart = MondayOf(project.DataDate);
        var cpmTasks = scheduleReader.ReadTasks(project.Id).ToDictionary(task => task.Id);
        var source = reader.ReadTasks(project.Id);
        if (source.Select(task => task.Id).Distinct().Count() != source.Count)
            throw new InvalidOperationException("Rolling work item IDs must be unique.");
        foreach (var task in source)
        {
            if (task.WeekNumber is < 1 or > 3 || task.StartDayOffset is < 0 or > 6 || task.FinishDayOffset is < 0 or > 6 || task.FinishDayOffset < task.StartDayOffset)
                throw new InvalidOperationException($"Invalid three-week date offsets for rolling task {task.Id.Value:D}.");
        }
        AllTasks = source.OrderBy(task => task.WeekNumber).ThenBy(task => task.StartDayOffset).ThenBy(task => task.Id.Value)
            .Select(task => new RollingTaskCardViewModel(task, WeekOneStart.AddDays((task.WeekNumber - 1) * 7),
                task.RelatedScheduleTaskId is { } relatedId && cpmTasks.TryGetValue(relatedId, out var relatedTask) ? relatedTask : null)).ToArray();
        var conditionSource = constraintReader?.ReadConstraints(project.Id)
            ?? (reader.GetType() == typeof(MockRollingPlanReader) ? new MockRollingConstraintReader().ReadConstraints(project.Id) : Array.Empty<RollingConstraint>());
        allConstraints = conditionSource.Select(c => new RollingConstraintItemViewModel(c)).ToArray();
        if (allConstraints.Select(c => c.Id).Distinct().Count() != allConstraints.Count || allConstraints.Any(c => AllTasks.All(t => t.Id != c.RollingTaskId)))
            throw new InvalidOperationException("Constraint IDs must be unique and each constraint must reference an existing rolling task.");
        ConstraintResponsibles = allConstraints.Select(c => c.ResponsibleParty).Distinct(StringComparer.CurrentCulture).OrderBy(s => s, StringComparer.CurrentCulture).ToArray();
        foreach (var card in AllTasks) card.SetConstraints(allConstraints.Where(c => c.RollingTaskId == card.Id).ToArray());
        allCommitments = (commitmentReader ?? (reader.GetType() == typeof(MockRollingPlanReader) ? new MockRollingCommitmentReader() : null))?.ReadCommitments(project.Id) ?? [];
        allProgressReports = (progressReader ?? (reader.GetType() == typeof(MockRollingPlanReader) ? new MockRollingProgressReportReader() : null))?.ReadReports(project.Id).Select(r => new RollingProgressReportItemViewModel(r)).ToArray() ?? [];
        if (allCommitments.Select(c => c.Id).Distinct().Count() != allCommitments.Count || allCommitments.Any(c => AllTasks.All(t => t.Id != c.RollingTaskId)))
            throw new InvalidOperationException("Commitment IDs must be unique and reference existing rolling tasks.");
        if (allProgressReports.Select(r => r.Id).Distinct().Count() != allProgressReports.Count || allProgressReports.Any(r => AllTasks.All(t => t.Id != r.RollingTaskId)))
            throw new InvalidOperationException("ProgressReportIds must be unique and reference existing rolling tasks.");
        SelectTaskCommand = new RelayCommand(parameter =>
        {
            if (parameter is RollingTaskId id) SelectTask(id);
        });
        SaveTemporaryProgressDraftCommand = new RelayCommand(_ => TemporaryProgressEntry?.SaveDraft());
        SimulateProgressSubmitCommand = new RelayCommand(_ => TemporaryProgressEntry?.SimulateSubmit());
        ShowConditionsTabCommand = new RelayCommand(_ => SelectedDetailTabIndex = 0);
        selectedTask = AllTasks.FirstOrDefault();
        if (selectedTask is not null) selectedTask.IsSelected = true;
        RefreshSelectedConstraints();
        RefreshSelectedExecution();
        RefreshTasks();
    }

    public string SearchText
    {
        get => searchText;
        set { if (searchText == value) return; searchText = value ?? string.Empty; Notify(); RefreshTasks(); }
    }

    public string StatusFilterKey
    {
        get => statusFilterKey;
        set { if (statusFilterKey == value) return; statusFilterKey = value ?? "all"; Notify(); RefreshTasks(); }
    }

    public RollingTaskId? SelectedTaskId => selectedTask?.Id;
    public RollingTaskCardViewModel? SelectedTask => selectedTask;
    public bool IsSelectedTaskVisible => selectedTask is not null &&
        (WeekOneTasks.Contains(selectedTask) || WeekTwoTasks.Contains(selectedTask) || WeekThreeTasks.Contains(selectedTask));
    public int VisibleTaskCount => WeekOneTasks.Count + WeekTwoTasks.Count + WeekThreeTasks.Count;
    public string WeekOneCountLabel => $"{WeekOneTasks.Count} 项 Mock 执行任务";
    public string WeekTwoCountLabel => $"{WeekTwoTasks.Count} 项 Mock 准备任务";
    public string WeekThreeCountLabel => $"{WeekThreeTasks.Count} 项 Mock 前瞻任务";
    public string FilterStatusLabel => string.IsNullOrWhiteSpace(searchText) && statusFilterKey == "all"
        ? "当前为 Mock 演示数据 · 不提交或保存正式三周计划"
        : $"当前显示 {VisibleTaskCount}/{AllTasks.Count} 项 Mock 演示任务";
    public string ConstraintCategoryFilterKey { get => categoryFilterKey; set { if (categoryFilterKey == value) return; categoryFilterKey = value ?? "all"; Notify(); RefreshSelectedConstraints(); } }
    public string ConstraintBlockerFilterKey { get => blockerFilterKey; set { if (blockerFilterKey == value) return; blockerFilterKey = value ?? "all"; Notify(); RefreshSelectedConstraints(); } }
    public string ConstraintResponsibleFilter { get => responsibleFilter; set { if (responsibleFilter == value) return; responsibleFilter = value ?? "all"; Notify(); RefreshSelectedConstraints(); } }
    public int SelectedTaskBlockingCount => selectedTask?.BlockingConstraintCount ?? 0;
    public string SelectedTaskReadinessLabel => selectedTask?.ConstraintSummaryLabel ?? "请选择任务";
    public int WeekOneBlockingCount => ConstraintsForWeek(1).Count(c => c.Status == RollingConstraintStatus.Blocked);
    public int WeekTwoPreparationCount => ConstraintsForWeek(2).Count(c => c.IsRequired && c.Status is RollingConstraintStatus.Unverified or RollingConstraintStatus.Issue or RollingConstraintStatus.Blocked);
    public int WeekThreeRiskCount => ConstraintsForWeek(3).Count(c => c.Status is RollingConstraintStatus.Issue or RollingConstraintStatus.Blocked);
    public string WeekOneConditionsLabel => $"影响执行的阻断条件 {WeekOneBlockingCount} 项";
    public string WeekTwoConditionsLabel => $"需提前准备 / 核验 {WeekTwoPreparationCount} 项";
    public string WeekThreeConditionsLabel => $"未来风险 / 工作面冲突 {WeekThreeRiskCount} 项";
    public int VisibleSelectedConstraintCount => SelectedTaskConstraints.Count;
    public string SelectedConstraintsSummary => selectedTask is null ? "请选择一项执行任务" :
        $"{SelectedTaskReadinessLabel}　·　已配置 {selectedTask.ConstraintCount} 项条件　·　当前筛选 {VisibleSelectedConstraintCount} 项";
    public RollingTaskCommitment? SelectedTaskCommitment => selectedTask is { WeekNumber: 1 } ? allCommitments.FirstOrDefault(c => c.RollingTaskId == selectedTask.Id) : null;
    public TemporaryProgressEntryViewModel? TemporaryProgressEntry => selectedTask is { WeekNumber: 1 } && temporaryEntries.TryGetValue(selectedTask.Id, out var entry) ? entry : null;
    public RollingExecutionConflictViewModel? SelectedExecutionConflict => selectedTask is null ? null :
        new RollingExecutionConflictViewModel(selectedTask, allConstraints.Where(c => c.RollingTaskId == selectedTask.Id && c.IsRequired && c.Status == RollingConstraintStatus.Blocked).ToArray());
    public bool HasSelectedExecutionConflict => SelectedExecutionConflict?.HasConflict == true;
    public int SelectedDetailTabIndex { get => selectedDetailTabIndex; set { if (selectedDetailTabIndex == value || value is < 0 or > 2) return; selectedDetailTabIndex = value; Notify(); } }
    public int WeekOneCommitmentCount => allCommitments.Count;
    public int WeekOneReportedTaskCount => allProgressReports.Select(r => r.RollingTaskId).Distinct().Count();
    public string WeekOneProgressSummary => $"本周承诺 {WeekOneCommitmentCount} 项 · 有Mock反馈 {WeekOneReportedTaskCount} 项";
    public string WeekOneProgressMetricLabel => $"反馈覆盖 {WeekOneReportedTaskCount}/{WeekOneCommitmentCount} 项任务 · 工程量按专业分别核验";
    public string ProgressDataBoundaryLabel => "本页进度为独立 Mock / 临时输入，不更新 CPM、S 曲线或 F1。";
    public bool HasSelectedWeekOneCommitment => SelectedTaskCommitment is not null;
    public string SelectedTaskExecutionNotice => selectedTask?.WeekNumber switch
    {
        1 => "当前选中 Week 1 承诺任务 · 下方输入仅为当前窗口临时演示状态",
        2 => "Week 2 以施工条件准备为主；本轮不要求填报实际进度。",
        3 => "Week 3 以风险前瞻为主；本轮不要求填报实际进度。",
        _ => "请选择一项执行任务。"
    };

    public bool SelectTask(RollingTaskId id)
    {
        var next = AllTasks.FirstOrDefault(task => task.Id == id);
        if (next is null) return false;
        if (ReferenceEquals(selectedTask, next)) return true;
        if (selectedTask is not null) selectedTask.IsSelected = false;
        selectedTask = next;
        selectedTask.IsSelected = true;
        Notify(nameof(SelectedTaskId)); Notify(nameof(SelectedTask));
        Notify(nameof(SelectedTaskBlockingCount)); Notify(nameof(SelectedTaskReadinessLabel)); Notify(nameof(SelectedConstraintsSummary));
        RefreshSelectedConstraints();
        RefreshSelectedExecution();
        return true;
    }

    public IReadOnlyList<RollingTaskCardViewModel> FindTasksForScheduleTask(TaskId taskId) =>
        AllTasks.Where(task => task.RelatedScheduleTaskId == taskId && task.HasRelatedScheduleTask).ToArray();

    public RollingTaskCardViewModel? FindTask(RollingTaskId id) => AllTasks.FirstOrDefault(task => task.Id == id);

    private void RefreshTasks()
    {
        WeekOneTasks.Clear(); WeekTwoTasks.Clear(); WeekThreeTasks.Clear();
        var query = searchText.Trim();
        var status = Enum.TryParse<RollingExecutionStatus>(statusFilterKey, out var parsed) ? parsed : (RollingExecutionStatus?)null;
        foreach (var task in AllTasks)
        {
            if (status is { } selectedStatus && task.Status != selectedStatus) continue;
            if (query.Length > 0 && task.SearchableText.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
            (task.WeekNumber switch { 1 => WeekOneTasks, 2 => WeekTwoTasks, _ => WeekThreeTasks }).Add(task);
        }
        Notify(nameof(VisibleTaskCount)); Notify(nameof(WeekOneCountLabel)); Notify(nameof(WeekTwoCountLabel));
        Notify(nameof(WeekThreeCountLabel)); Notify(nameof(FilterStatusLabel));
        Notify(nameof(IsSelectedTaskVisible));
        Notify(nameof(WeekOneBlockingCount)); Notify(nameof(WeekTwoPreparationCount)); Notify(nameof(WeekThreeRiskCount));
        Notify(nameof(WeekOneConditionsLabel)); Notify(nameof(WeekTwoConditionsLabel)); Notify(nameof(WeekThreeConditionsLabel));
    }

    private IReadOnlyList<RollingConstraintItemViewModel> ConstraintsForWeek(int week) =>
        allConstraints.Where(c => (c.Status is RollingConstraintStatus.Blocked or RollingConstraintStatus.Issue or RollingConstraintStatus.Unverified) && AllTasks.Any(t => t.WeekNumber == week && t.Id == c.RollingTaskId)).ToArray();

    private void RefreshSelectedConstraints()
    {
        SelectedTaskConstraints.Clear();
        if (selectedTask is null) return;
        var rows = allConstraints.Where(c => c.RollingTaskId == selectedTask.Id);
        if (categoryFilterKey != "all" && Enum.TryParse<RollingConstraintCategory>(categoryFilterKey, out var category)) rows = rows.Where(c => c.Category == category);
        if (blockerFilterKey == "blocking") rows = rows.Where(c => c.Status == RollingConstraintStatus.Blocked);
        else if (blockerFilterKey == "issues") rows = rows.Where(c => c.Status == RollingConstraintStatus.Issue);
        if (responsibleFilter != "all") rows = rows.Where(c => c.ResponsibleParty == responsibleFilter);
        foreach (var row in rows) SelectedTaskConstraints.Add(row);
        Notify(nameof(VisibleSelectedConstraintCount)); Notify(nameof(SelectedConstraintsSummary));
    }

    private void RefreshSelectedExecution()
    {
        SelectedTaskProgressReports.Clear();
        if (selectedTask is not null)
            foreach (var report in allProgressReports.Where(r => r.RollingTaskId == selectedTask.Id).OrderByDescending(r => r.ReportedAt)) SelectedTaskProgressReports.Add(report);
        if (SelectedTaskCommitment is { } commitment && !temporaryEntries.ContainsKey(commitment.RollingTaskId))
            temporaryEntries[commitment.RollingTaskId] = new TemporaryProgressEntryViewModel(commitment);
        Notify(nameof(SelectedTaskCommitment)); Notify(nameof(TemporaryProgressEntry));
        Notify(nameof(HasSelectedWeekOneCommitment)); Notify(nameof(SelectedTaskExecutionNotice));
        Notify(nameof(SelectedExecutionConflict)); Notify(nameof(HasSelectedExecutionConflict));
    }

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
    private static string FormatWeek(DateOnly start, DateOnly end) => $"{start:yyyy.MM.dd} – {end:yyyy.MM.dd}";
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
