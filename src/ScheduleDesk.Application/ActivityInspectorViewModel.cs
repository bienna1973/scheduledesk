using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

/// <summary>Read-only display item built from the shared schedule task and relationship sources.</summary>
public sealed class ActivityInspectorRelationItem(TaskId relatedTaskId, ScheduleRelation relation, ScheduleTask relatedTask)
    : INotifyPropertyChanged
{
    private string visibilityLabel = "当前未显示";
    public event PropertyChangedEventHandler? PropertyChanged;
    public TaskId RelatedTaskId { get; } = relatedTaskId;
    public string WbsCode { get; } = relatedTask.WbsCode;
    public string Name { get; } = relatedTask.Name;
    public string DisplayLabel { get; } = $"{relatedTask.WbsCode}  ·  {relatedTask.Name}";
    public string RelationType { get; } = relation.TypeLabel;
    public string LagLabel { get; } = $"{relation.LagDays.ToString("+0.##;-0.##;0", System.Globalization.CultureInfo.InvariantCulture)} 天";
    public ScheduleRelationScope Scope { get; } = relation.Scope;
    public string ScopeLabel => Scope switch
    {
        ScheduleRelationScope.CpmLogic => "CPM逻辑关系 · Mock",
        ScheduleRelationScope.FieldCoordination => "现场执行协同 · Mock",
        _ => "未分类关系 · Mock"
    };
    public string VisibilityLabel { get => visibilityLabel; private set { if (visibilityLabel == value) return; visibilityLabel = value; Notify(); } }

    internal void UpdateVisibility(bool inWbsView, bool inViewport) => VisibilityLabel = !inWbsView
        ? "当前已折叠或筛选隐藏"
        : !inViewport ? "超出当前滚动视口" : "当前可见";

    private void Notify([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new(propertyName));
}

/// <summary>Read-only task detail context; it contains no editing or persistence commands.</summary>
public sealed class ActivityInspectorViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyDictionary<TaskId, ScheduleTask> tasksById;
    private readonly IReadOnlyList<ScheduleRelation> relations;
    private HashSet<TaskId> visibleIds = [];
    private HashSet<TaskId> viewportIds = [];
    private TaskId? selectedTaskId;
    private ScheduleTask? selectedTask;
    private bool isExpanded = true;
    private readonly Func<TaskId, IReadOnlyList<RollingTaskCardViewModel>> relatedRollingTasks;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ActivityInspectorRelationItem> Predecessors { get; } = [];
    public ObservableCollection<ActivityInspectorRelationItem> Successors { get; } = [];
    public ObservableCollection<RollingTaskCardViewModel> RelatedRollingTasks { get; } = [];
    public TaskId? SelectedTaskId { get => selectedTaskId; private set { if (selectedTaskId == value) return; selectedTaskId = value; Notify(); } }
    public ScheduleTask? SelectedTask { get => selectedTask; private set { if (ReferenceEquals(selectedTask, value)) return; selectedTask = value; NotifyTaskFields(); } }
    public bool HasSelection => SelectedTask is not null;
    public bool IsExpanded { get => isExpanded; set { if (isExpanded == value) return; isExpanded = value; Notify(); Notify(nameof(ExpandButtonLabel)); } }
    public string ExpandButtonLabel => IsExpanded ? "收起详情" : "展开详情";
    public string WbsCode => SelectedTask?.WbsCode ?? "未选择工作项";
    public string Name => SelectedTask?.Name ?? "选择一项任务后查看只读Mock详情";
    public string TaskIdLabel => SelectedTask?.Id.Value.ToString("D") ?? "—";
    public string TaskIdLine => $"TaskId：{TaskIdLabel}";
    public string KindLabel => SelectedTask?.Kind switch
    {
        ScheduleTaskKind.Summary => "摘要任务",
        ScheduleTaskKind.CpmActivity => "CPM活动 · Mock",
        ScheduleTaskKind.Milestone => "里程碑 · Mock",
        ScheduleTaskKind.WbsLevel => "WBS层级",
        _ => "未录入"
    };
    public string ParentLabel => SelectedTask is null ? "—" : SelectedTask.ParentId is { } parentId && tasksById.TryGetValue(parentId, out var parent)
        ? $"{parent.WbsCode} · {parent.Name}" : "无上级工作项";
    public string WorkContent => string.IsNullOrWhiteSpace(SelectedTask?.Description) ? "未录入" : SelectedTask.Description;
    public string WorkScope => "未录入";
    public string PlannedStartLabel => SelectedTask?.PlannedStart.ToString("yyyy-MM-dd") ?? "—";
    public string PlannedFinishLabel => SelectedTask?.PlannedFinish.ToString("yyyy-MM-dd") ?? "—";
    public string PlannedDurationLabel => SelectedTask is { } task ? $"{task.PlannedDurationDays:0.#} 天" : "—";
    public string PlanLine => SelectedTask is { } task ? $"计划工期：{task.PlannedDurationDays:0.#} 天" : "计划工期：未录入";
    public string PercentLabel => SelectedTask is { } task ? $"{task.PercentComplete:0.#}%" : "—";
    public string StatusLabel => SelectedTask?.Status switch
    {
        ScheduleTaskStatus.NotStarted => "未开始",
        ScheduleTaskStatus.InProgress => "进行中",
        ScheduleTaskStatus.AtRisk => "有风险",
        ScheduleTaskStatus.Complete => "已完成",
        _ => "未录入"
    };
    public string CollapsedSummary => SelectedTask is { } task
        ? $"{task.WbsCode}  {task.Name}  ·  {KindLabel}  ·  {StatusLabel}  ·  {task.PercentComplete:0.#}%  ·  前 {Predecessors.Count} / 后 {Successors.Count}  ·  Mock"
        : "尚未选择任务 · 只读Mock详情";
    public string ProgressLine => SelectedTask is { } task ? $"完成率：{task.PercentComplete:0.#}%  ·  状态：{StatusLabel}" : "完成率：未录入  ·  状态：未录入";

    public ActivityInspectorViewModel(IReadOnlyList<ScheduleTask> tasks, IReadOnlyList<ScheduleRelation> relations,
        Func<TaskId, IReadOnlyList<RollingTaskCardViewModel>>? relatedRollingTasks = null)
    {
        tasksById = tasks.ToDictionary(task => task.Id);
        this.relations = relations;
        this.relatedRollingTasks = relatedRollingTasks ?? (_ => Array.Empty<RollingTaskCardViewModel>());
    }

    public void Select(TaskId? taskId)
    {
        if (taskId == SelectedTaskId && (taskId is null || SelectedTask?.Id == taskId)) return;
        SelectedTaskId = taskId;
        SelectedTask = taskId is { } id && tasksById.TryGetValue(id, out var task) ? task : null;
        RefreshRelations();
        RefreshRollingTasks();
        Notify(nameof(HasSelection));
        Notify(nameof(CollapsedSummary));
    }

    private void RefreshRollingTasks()
    {
        RelatedRollingTasks.Clear();
        if (SelectedTaskId is { } id)
            foreach (var rollingTask in relatedRollingTasks(id)) RelatedRollingTasks.Add(rollingTask);
        Notify(nameof(RelatedRollingTasks));
        Notify(nameof(RelatedRollingTaskCountLabel));
        Notify(nameof(HasRelatedRollingTasks));
    }

    public bool HasRelatedRollingTasks => RelatedRollingTasks.Count > 0;
    public string RelatedRollingTaskCountLabel => RelatedRollingTasks.Count == 0
        ? "暂无关联三周任务"
        : $"关联三周任务 · {RelatedRollingTasks.Count} 项";

    /// <summary>Receives WBS visibility separately from task and relation data so status never changes identity.</summary>
    public void SetVisibilitySnapshot(IEnumerable<TaskId> visibleTaskIds, IEnumerable<TaskId> viewportTaskIds)
    {
        visibleIds = visibleTaskIds.ToHashSet();
        viewportIds = viewportTaskIds.ToHashSet();
        RefreshRelationVisibility();
    }

    public void SetViewportTaskIds(IEnumerable<TaskId> viewportTaskIds)
    {
        viewportIds = viewportTaskIds.ToHashSet();
        RefreshRelationVisibility();
    }

    public void SetWbsVisibleTaskIds(IEnumerable<TaskId> visibleTaskIds)
    {
        visibleIds = visibleTaskIds.ToHashSet();
        viewportIds.IntersectWith(visibleIds);
        RefreshRelationVisibility();
    }

    private void RefreshRelationVisibility()
    {
        foreach (var item in Predecessors.Concat(Successors))
            item.UpdateVisibility(visibleIds.Contains(item.RelatedTaskId), viewportIds.Contains(item.RelatedTaskId));
    }

    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    private void RefreshRelations()
    {
        Predecessors.Clear();
        Successors.Clear();
        if (SelectedTaskId is not { } id) return;
        foreach (var relation in relations.Where(relation => relation.SuccessorId == id))
            if (tasksById.TryGetValue(relation.PredecessorId, out var related)) Predecessors.Add(CreateItem(relation.PredecessorId, relation, related));
        foreach (var relation in relations.Where(relation => relation.PredecessorId == id))
            if (tasksById.TryGetValue(relation.SuccessorId, out var related)) Successors.Add(CreateItem(relation.SuccessorId, relation, related));
    }

    private ActivityInspectorRelationItem CreateItem(TaskId relatedId, ScheduleRelation relation, ScheduleTask related)
    {
        var item = new ActivityInspectorRelationItem(relatedId, relation, related);
        item.UpdateVisibility(visibleIds.Contains(relatedId), viewportIds.Contains(relatedId));
        return item;
    }

    private void NotifyTaskFields()
    {
        foreach (var property in new[] { nameof(HasSelection), nameof(WbsCode), nameof(Name), nameof(TaskIdLabel), nameof(TaskIdLine), nameof(KindLabel), nameof(ParentLabel), nameof(WorkContent), nameof(WorkScope), nameof(PlannedStartLabel), nameof(PlannedFinishLabel), nameof(PlannedDurationLabel), nameof(PlanLine), nameof(PercentLabel), nameof(StatusLabel), nameof(CollapsedSummary), nameof(ProgressLine) }) Notify(property);
    }

    private void Notify([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new(propertyName));
}
