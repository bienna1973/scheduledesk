using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public sealed class ScheduleTaskRowViewModel(ScheduleTask task, int depth) : INotifyPropertyChanged
{
    private bool isCurrentSelection;
    private bool isExpanded;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ScheduleTask Task { get; } = task;
    public TaskId TaskId => Task.Id;
    public TaskId? ParentId => Task.ParentId;
    public string WbsCode => Task.WbsCode;
    public string Name => Task.Name;
    public int Depth { get; } = depth;
    public double PlannedDurationDays => Task.PlannedDurationDays;
    public DateOnly PlannedStart => Task.PlannedStart;
    public DateOnly PlannedFinish => Task.PlannedFinish;
    public string PlannedStartLabel => $"始 {Task.PlannedStart:yy/MM/dd}";
    public string PlannedFinishLabel => $"完 {Task.PlannedFinish:yy/MM/dd}";
    public double PercentComplete => Task.PercentComplete;
    public string PercentLabel => $"{Task.PercentComplete:0.#}%";
    public ScheduleTaskStatus Status => Task.Status;
    public string StatusLabel => Task.Status switch { ScheduleTaskStatus.NotStarted => "未开始", ScheduleTaskStatus.InProgress => "进行中", ScheduleTaskStatus.Complete => "完成", _ => "有风险" };
    public string KindLabel => Task.Kind switch { ScheduleTaskKind.Summary => "摘要任务", ScheduleTaskKind.CpmActivity => "CPM活动 · Mock", ScheduleTaskKind.Milestone => "里程碑 · Mock", _ => "WBS层级" };
    public string KindColor => Task.Kind switch { ScheduleTaskKind.Summary => "#31566C", ScheduleTaskKind.CpmActivity => "#25848A", ScheduleTaskKind.Milestone => "#9A7442", _ => "#8B7658" };
    private bool hasChildren;
    public bool HasChildren { get => hasChildren; internal set { if (hasChildren == value) return; hasChildren = value; Notify(); Notify(nameof(ExpandGlyph)); } }
    public string ExpandGlyph => !HasChildren ? string.Empty : IsExpanded ? "−" : "+";
    public bool IsExpanded { get => isExpanded; internal set { if (isExpanded == value) return; isExpanded = value; Notify(); Notify(nameof(ExpandGlyph)); } }
    public bool IsCurrentSelection { get => isCurrentSelection; internal set { isCurrentSelection = value; Notify(); } }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class ScheduleViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyList<ScheduleTask> tasks;
    private readonly Dictionary<TaskId, ScheduleTaskRowViewModel> rowCache;
    private readonly Dictionary<TaskId, List<ScheduleTask>> children;
    private readonly HashSet<TaskId> collapsed = [];
    private readonly HashSet<TaskId> filterCollapsed = [];
    private readonly Action<TaskId> onTaskSelected;
    private readonly IReadOnlyList<ScheduleTaskRowViewModel> allRows;
    private string searchText = string.Empty;
    private ScheduleTaskStatus? statusFilter;
    private (string SearchText, ScheduleTaskStatus? StatusFilter)? savedFilterState;
    private GanttRelationshipMode relationshipMode = GanttRelationshipMode.SelectedTask;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ScheduleTaskRowViewModel> VisibleRows { get; } = [];
    public ObservableCollection<ScheduleTaskRowViewModel> GanttRows => VisibleRows;
    public IReadOnlyList<ScheduleTaskRowViewModel> AllRows => allRows;
    public DateOnly DataDate { get; }
    public IReadOnlyList<ScheduleRelation> Relations { get; }
    public ActivityInspectorViewModel Inspector { get; }
    public GanttRelationshipMode RelationshipMode { get => relationshipMode; set { if (relationshipMode == value) return; relationshipMode = value; Notify(); } }
    public IReadOnlyList<ScheduleTaskStatus?> StatusFilters { get; } = [null, ScheduleTaskStatus.NotStarted, ScheduleTaskStatus.InProgress, ScheduleTaskStatus.AtRisk, ScheduleTaskStatus.Complete];
    public string SearchText { get => searchText; set { if (searchText == value) return; searchText = value ?? string.Empty; filterCollapsed.Clear(); Notify(); RefreshRows(); } }
    public ScheduleTaskStatus? StatusFilter { get => statusFilter; set { if (statusFilter == value) return; statusFilter = value; filterCollapsed.Clear(); Notify(); RefreshRows(); } }
    public TaskId? SelectedTaskId { get; private set; }
    public ScheduleTaskRowViewModel? SelectedVisibleTask => VisibleRows.FirstOrDefault(row => row.TaskId == SelectedTaskId);
    public bool HasSelectedTask => SelectedTaskId is not null;
    public bool IsSelectedHidden => HasSelectedTask && SelectedVisibleTask is null;
    public bool HasRestorableFilterState => savedFilterState is not null;
    public string SelectedTaskSummary => SelectedTaskId is { } id && rowCache.TryGetValue(id, out var row)
        ? $"当前选择：{row.WbsCode}  {row.Name}  ·  {row.KindLabel}  ·  {id.Value:D}"
        : "选择一项任务后，此处保留稳定TaskId上下文；Activity Inspector将在后续阶段实施。";
    public int TaskCount => tasks.Count;
    public bool IsMock => true;
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand ToggleExpandCommand { get; }

    public ScheduleViewModel(IScheduleReader reader, Guid projectId, DateOnly dataDate, Action<TaskId> onTaskSelected,
        Func<TaskId, IReadOnlyList<RollingTaskCardViewModel>>? relatedRollingTasks = null)
    {
        tasks = reader.ReadTasks(projectId);
        Relations = reader is IScheduleRelationshipReader relationships ? relationships.ReadRelations(projectId) : Array.Empty<ScheduleRelation>();
        Inspector = new ActivityInspectorViewModel(tasks, Relations, relatedRollingTasks);
        DataDate = dataDate;
        this.onTaskSelected = onTaskSelected;
        if (tasks.Select(t => t.Id).Distinct().Count() != tasks.Count) throw new InvalidOperationException("Schedule Mock contains duplicate TaskId values.");
        var ids = tasks.Select(t => t.Id).ToHashSet();
        if (Relations.Any(relation => !ids.Contains(relation.PredecessorId) || !ids.Contains(relation.SuccessorId) ||
            relation.PredecessorId == relation.SuccessorId || !double.IsFinite(relation.LagDays) || !Enum.IsDefined(relation.Kind) || !Enum.IsDefined(relation.Scope)))
            throw new InvalidOperationException("Schedule Mock relation contains an invalid task identity or Lag.");
        if (tasks.Any(t => t.ParentId is { } parent && !ids.Contains(parent))) throw new InvalidOperationException("Schedule Mock contains an unknown parent TaskId.");
        var map = tasks.ToDictionary(t => t.Id);
        if (tasks.Any(t => t.ParentId == t.Id)) throw new InvalidOperationException("Schedule Mock contains a self parent.");
        ValidateNoCycles(map);
        children = tasks.GroupBy(t => t.ParentId).ToDictionary(g => g.Key ?? default, g => g.ToList());
        rowCache = tasks.ToDictionary(t => t.Id, t => new ScheduleTaskRowViewModel(t, GetDepth(t, map)));
        allRows = tasks.Select(t => rowCache[t.Id]).ToArray();
        foreach (var row in rowCache.Values) row.HasChildren = children.TryGetValue(row.TaskId, out var childRows) && childRows.Count > 0;
        ExpandAllCommand = new RelayCommand(_ => { (HasActiveFilter ? filterCollapsed : collapsed).Clear(); RefreshRows(); });
        CollapseAllCommand = new RelayCommand(_ => { var state = HasActiveFilter ? filterCollapsed : collapsed; state.Clear(); foreach (var row in rowCache.Values.Where(r => r.HasChildren)) state.Add(row.TaskId); RefreshRows(); });
        ToggleExpandCommand = new RelayCommand(p => { if (p is TaskId id && rowCache.TryGetValue(id, out var row) && row.HasChildren) { var state = HasActiveFilter ? filterCollapsed : collapsed; if (!state.Add(id)) state.Remove(id); RefreshRows(); } });
        RefreshRows();
    }

    public void SelectTask(TaskId taskId)
    {
        if (!rowCache.TryGetValue(taskId, out var selected)) return;
        SelectedTaskId = taskId;
        foreach (var row in rowCache.Values) row.IsCurrentSelection = row.TaskId == taskId;
        Inspector.Select(taskId);
        Notify(nameof(SelectedTaskId)); Notify(nameof(SelectedTaskSummary)); NotifySelectionVisibility();
        onTaskSelected(taskId);
    }

    public bool IsHiddenByFilter(TaskId taskId) => rowCache.TryGetValue(taskId, out var row) &&
        HasActiveFilter && !Matches(row.Task);

    /// <summary>Temporarily clears only filters excluding the requested task and preserves their prior values for explicit restore.</summary>
    public bool TemporarilyRevealTaskFromFilters(TaskId taskId)
    {
        if (!rowCache.TryGetValue(taskId, out var row)) return false;
        // Each explicit reveal captures the immediately preceding filter state. A later reveal
        // supersedes an older unrestored snapshot so the restore button remains predictable.
        savedFilterState = (SearchText, StatusFilter);
        Notify(nameof(HasRestorableFilterState));
        if (!string.IsNullOrWhiteSpace(SearchText) &&
            !(row.WbsCode.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase) || row.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)))
            SearchText = string.Empty;
        if (StatusFilter is { } filter && row.Status != filter) StatusFilter = null;
        return true;
    }

    public bool RestorePreviousFilters()
    {
        if (savedFilterState is not { } state) return false;
        savedFilterState = null;
        SearchText = state.SearchText;
        StatusFilter = state.StatusFilter;
        Notify(nameof(HasRestorableFilterState));
        return true;
    }

    /// <summary>Explicit navigation may expand ancestors; clearing a filter requires the separate reveal action.</summary>
    public bool RevealSelectedTask(bool clearFilters = false)
    {
        if (SelectedTaskId is not { } id) return false;
        if (clearFilters) { SearchText = string.Empty; StatusFilter = null; }
        return RevealTask(id);
    }

    public bool RevealTask(TaskId id)
    {
        if (!rowCache.ContainsKey(id)) return false;
        if (VisibleRows.Any(row => row.TaskId == id)) return true;
        if (HasActiveFilter)
        {
            var candidates = tasks.Where(Matches).Select(task => task.Id).ToHashSet();
            foreach (var match in candidates.ToArray())
                for (var parent = rowCache[match].ParentId; parent is { } parentId; parent = rowCache[parentId].ParentId) candidates.Add(parentId);
            if (!candidates.Contains(id)) return false;
        }
        var state = HasActiveFilter ? filterCollapsed : collapsed;
        for (var parent = rowCache[id].ParentId; parent is { } parentId; parent = rowCache[parentId].ParentId) state.Remove(parentId);
        RefreshRows();
        return VisibleRows.Any(row => row.TaskId == id);
    }

    private void NotifySelectionVisibility()
    {
        Notify(nameof(SelectedVisibleTask)); Notify(nameof(HasSelectedTask)); Notify(nameof(IsSelectedHidden));
    }

    public void RefreshRows()
    {
        var matching = tasks.Where(Matches).Select(t => t.Id).ToHashSet();
        var filtered = HasActiveFilter;
        if (filtered)
            foreach (var id in matching.ToArray())
                for (var parent = rowCache[id].ParentId; parent is { } parentId; parent = rowCache[parentId].ParentId) matching.Add(parentId);

        var flattened = new List<ScheduleTaskRowViewModel>();
        if (children.TryGetValue(default, out var roots))
            foreach (var root in roots) AddVisible(root);
        VisibleRows.Clear();
        foreach (var row in flattened) VisibleRows.Add(row);
        Inspector.SetWbsVisibleTaskIds(VisibleRows.Select(row => row.TaskId));
        Notify(nameof(TaskCount));
        NotifySelectionVisibility();

        void AddVisible(ScheduleTask task)
        {
            if (filtered && !matching.Contains(task.Id)) return;
            var row = rowCache[task.Id];
            row.IsExpanded = filtered ? !filterCollapsed.Contains(task.Id) : !collapsed.Contains(task.Id);
            flattened.Add(row);
            if (row.IsExpanded && children.TryGetValue(task.Id, out var descendants))
                foreach (var child in descendants) AddVisible(child);
        }
    }

    private bool HasActiveFilter => !string.IsNullOrWhiteSpace(SearchText) || StatusFilter is not null;
    private bool Matches(ScheduleTask task) =>
        (StatusFilter is null || task.Status == StatusFilter) &&
        (string.IsNullOrWhiteSpace(SearchText) || task.WbsCode.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase) || task.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase));

    private static int GetDepth(ScheduleTask task, IReadOnlyDictionary<TaskId, ScheduleTask> map)
    {
        var depth = 0;
        var parent = task.ParentId;
        while (parent is { } id) { depth++; parent = map[id].ParentId; }
        return depth;
    }

    private static void ValidateNoCycles(IReadOnlyDictionary<TaskId, ScheduleTask> map)
    {
        foreach (var task in map.Values)
        {
            var seen = new HashSet<TaskId> { task.Id };
            var parent = task.ParentId;
            while (parent is { } id)
            {
                if (!seen.Add(id)) throw new InvalidOperationException("Schedule Mock contains a parent cycle.");
                parent = map[id].ParentId;
            }
        }
    }

    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
