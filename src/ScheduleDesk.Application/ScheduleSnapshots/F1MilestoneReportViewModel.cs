using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ScheduleDesk.Scheduling;

namespace ScheduleDesk.Application.ScheduleSnapshots;

public sealed record F1MilestoneRowView(
    string TaskId,
    string Kind,
    string ForecastFinishText,
    string CalendarId,
    string ContractVarianceText,
    string ApprovedPlanVarianceText,
    string InternalVarianceText,
    string DrivingLinksText,
    string DrivingPathsText,
    string NearPathsText,
    string WarningsText);

/// <summary>Read-only P2-D view model integrating P2-C multi-milestone reporting with persisted F1 snapshots and canonical JSON inputs.</summary>
public sealed class F1MilestoneReportViewModel : INotifyPropertyChanged
{
    private readonly ISnapshotHistoryReaderFactory readerFactory;
    private readonly Func<string, Task<string>> readTextFileAsync;
    private string sourceLabel = "未加载数据库或规范 F1 输入";
    private string statusText = "请选择已有 SQLite 数据库或加载合成规范 F1 JSON。此工作台只读，不修改数据库。";
    private string? errorText;
    private string reportStatus = "Empty";
    private string diagnosticText = "尚未运行分析。";
    private string baseProvenanceSummary = "无溯源信息。";
    private string provenanceSummary = "无溯源信息。";
    private string targetTaskIdsText = "";
    private string secondsPerWorkingDayText = "28800";
    private string nearThresholdSecondsText = "28800";
    private string maxPathsText = "16";
    private string? rawReportJson;
    private string? activeCanonicalJson;
    private SnapshotBrowserProject? selectedProject;
    private F1WeeklySnapshotRecord? selectedF1Snapshot;
    private F1MilestoneRowView? selectedMilestone;
    private int busyCount;
    private long sourceGeneration;
    private long projectGeneration;

    public F1MilestoneReportViewModel(ISnapshotHistoryReaderFactory readerFactory)
        : this(readerFactory, static path => File.ReadAllTextAsync(path))
    {
    }

    internal F1MilestoneReportViewModel(ISnapshotHistoryReaderFactory readerFactory, Func<string, Task<string>> readTextFileAsync)
    {
        this.readerFactory = readerFactory ?? throw new ArgumentNullException(nameof(readerFactory));
        this.readTextFileAsync = readTextFileAsync ?? throw new ArgumentNullException(nameof(readTextFileAsync));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<SnapshotBrowserProject> Projects { get; } = [];
    public ObservableCollection<F1WeeklySnapshotRecord> F1Snapshots { get; } = [];
    public ObservableCollection<F1MilestoneRowView> Milestones { get; } = [];

    public string SourceLabel { get => sourceLabel; private set => Set(ref sourceLabel, value); }
    public string StatusText { get => statusText; private set => Set(ref statusText, value); }
    public string? ErrorText { get => errorText; private set => Set(ref errorText, value); }
    public string ReportStatus { get => reportStatus; private set => Set(ref reportStatus, value); }
    public string DiagnosticText { get => diagnosticText; private set => Set(ref diagnosticText, value); }
    public string ProvenanceSummary { get => provenanceSummary; private set => Set(ref provenanceSummary, value); }
    public string? RawReportJson { get => rawReportJson; private set => Set(ref rawReportJson, value); }
    public bool IsBusy { get => busyCount > 0; private set { busyCount = Math.Max(0, busyCount + (value ? 1 : -1)); OnPropertyChanged(); } }

    public string TargetTaskIdsText { get => targetTaskIdsText; set => Set(ref targetTaskIdsText, value); }
    public string SecondsPerWorkingDayText { get => secondsPerWorkingDayText; set => Set(ref secondsPerWorkingDayText, value); }
    public string NearThresholdSecondsText { get => nearThresholdSecondsText; set => Set(ref nearThresholdSecondsText, value); }
    public string MaxPathsText { get => maxPathsText; set => Set(ref maxPathsText, value); }

    public SnapshotBrowserProject? SelectedProject
    {
        get => selectedProject;
        set
        {
            if (ReferenceEquals(selectedProject, value)) return;
            selectedProject = value; OnPropertyChanged();
            long srcGen = Interlocked.Read(ref sourceGeneration);
            long projGen = Interlocked.Increment(ref projectGeneration);
            string? dbPath = activeDbPath;
            _ = LoadF1SnapshotsAsync(srcGen, projGen, dbPath, value);
        }
    }

    public F1WeeklySnapshotRecord? SelectedF1Snapshot
    {
        get => selectedF1Snapshot;
        set
        {
            if (ReferenceEquals(selectedF1Snapshot, value)) return;
            selectedF1Snapshot = value; OnPropertyChanged();
            ErrorText = null;
            if (value is not null)
            {
                activeCanonicalJson = value.CanonicalInputJson;
                baseProvenanceSummary = FormatSnapshotProvenance(value);
                ProvenanceSummary = baseProvenanceSummary;
                StatusText = $"已选中 F1 周期 {value.CycleNumber} 修订 {value.RevisionNumber}（{value.DataDateUtc:yyyy-MM-dd HH:mm:ss} UTC）。点击“运行只读分析”计算里程碑报告。";
                ClearReportOutput("Ready", "已载入已审批 F1 规范输入，待运行分析。");
            }
            else
            {
                activeCanonicalJson = null;
                baseProvenanceSummary = selectedProject is null
                    ? "无溯源信息。"
                    : $"ProjectId: {selectedProject.ProjectId:D} | 未选中 F1 快照。";
                ProvenanceSummary = baseProvenanceSummary;
                ClearReportOutput("Empty", "请选择一条已审批 F1 快照。");
            }
        }
    }

    public F1MilestoneRowView? SelectedMilestone
    {
        get => selectedMilestone;
        set => Set(ref selectedMilestone, value);
    }

    private string? activeDbPath;

    public async Task OpenDatabaseAsync(string databasePath)
    {
        long gen = Interlocked.Increment(ref sourceGeneration);
        ClearAll();
        activeDbPath = databasePath;
        baseProvenanceSummary = "SQLite 只读输入 (待加载工程): " + Path.GetFileName(databasePath);
        ProvenanceSummary = baseProvenanceSummary;
        SourceLabel = "SQLite (Synthetic/Test, 只读): " + databasePath;
        IsBusy = true;
        try
        {
            var projects = await Task.Run(() => readerFactory.OpenExistingReadOnly(databasePath).ListProjects());
            if (gen != Interlocked.Read(ref sourceGeneration)) return;
            foreach (var p in projects) Projects.Add(p);
            if (Projects.Count == 0)
            {
                ReportStatus = "Empty";
                DiagnosticText = "数据库没有可浏览的 Synthetic/Test 工程记录。";
                StatusText = "当前 SQLite 没有可浏览的 Synthetic/Test 工程或 F1 快照。";
                return;
            }
            StatusText = $"已以只读模式加载 {Projects.Count} 个 Synthetic/Test 工程。";
            SelectedProject = Projects[0];
        }
        catch (Exception ex)
        {
            if (gen != Interlocked.Read(ref sourceGeneration)) return;
            ErrorText = ex.Message;
            ReportStatus = "Error";
            DiagnosticText = ex.Message;
            StatusText = "打开只读 SQLite 失败：" + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private async Task LoadF1SnapshotsAsync(long srcGen, long projGen, string? dbPath, SnapshotBrowserProject? project)
    {
        F1Snapshots.Clear();
        SelectedF1Snapshot = null;
        activeCanonicalJson = null;
        ErrorText = null;
        baseProvenanceSummary = project is null
            ? "无溯源信息。"
            : $"ProjectId: {project.ProjectId:D} | 正在加载 F1 周快照...";
        ProvenanceSummary = baseProvenanceSummary;
        ClearReportOutput("Empty", "请选择一条已审批 F1 快照。");
        if (project is null || string.IsNullOrWhiteSpace(dbPath)) return;

        IsBusy = true;
        try
        {
            var list = await Task.Run(() => readerFactory.OpenExistingReadOnly(dbPath).ListF1Snapshots(project.ProjectId));
            if (srcGen != Interlocked.Read(ref sourceGeneration) || projGen != Interlocked.Read(ref projectGeneration)) return;
            foreach (var item in list) F1Snapshots.Add(item);
            if (F1Snapshots.Count == 0)
            {
                ReportStatus = "NoF1Snapshots";
                baseProvenanceSummary = $"ProjectId: {project.ProjectId:D} | 无已审批 F1 周快照。";
                ProvenanceSummary = baseProvenanceSummary;
                DiagnosticText = "当前工程尚未持久化任何 F1WeeklySnapshots 记录（或数据库为 Schema v1/v2）。";
                StatusText = $"工程 {project.Name} 下没有 F1 周快照。";
                return;
            }
            SelectedF1Snapshot = F1Snapshots[^1];
        }
        catch (Exception ex)
        {
            if (srcGen != Interlocked.Read(ref sourceGeneration) || projGen != Interlocked.Read(ref projectGeneration)) return;
            baseProvenanceSummary = $"ProjectId: {project.ProjectId:D} | 加载 F1 周快照失败。";
            ProvenanceSummary = baseProvenanceSummary;
            ErrorText = ex.Message;
            ReportStatus = "Error";
            DiagnosticText = ex.Message;
            StatusText = $"加载工程 {project.Name} 的 F1 周快照失败：" + ex.Message;
        }
        finally { IsBusy = false; }
    }

    public async Task LoadCanonicalJsonAsync(string canonicalJsonPath, string? optionsJsonPath = null)
    {
        long gen = Interlocked.Increment(ref sourceGeneration);
        ClearAll();
        SourceLabel = "规范 F1 JSON (Synthetic/Test, 只读): " + canonicalJsonPath;
        baseProvenanceSummary = $"Direct Canonical JSON | File: {Path.GetFileName(canonicalJsonPath)} | 正在加载...";
        ProvenanceSummary = baseProvenanceSummary;
        IsBusy = true;
        try
        {
            string canonical = await readTextFileAsync(canonicalJsonPath);
            if (gen != Interlocked.Read(ref sourceGeneration)) return;

            string? optText = null;
            if (!string.IsNullOrWhiteSpace(optionsJsonPath) && File.Exists(optionsJsonPath))
            {
                optText = await readTextFileAsync(optionsJsonPath);
                if (gen != Interlocked.Read(ref sourceGeneration)) return;
            }

            if (optText is not null)
            {
                var parsedOpt = MilestoneReportOptions.FromJson(optText);
                SecondsPerWorkingDayText = parsedOpt.SecondsPerWorkingDay.ToString(CultureInfo.InvariantCulture);
                NearThresholdSecondsText = parsedOpt.NearThresholdSeconds.ToString(CultureInfo.InvariantCulture);
                MaxPathsText = parsedOpt.MaxPaths.ToString(CultureInfo.InvariantCulture);
                TargetTaskIdsText = parsedOpt.FinishTargets is { Count: > 0 }
                    ? string.Join(", ", parsedOpt.FinishTargets.Select(t => t.TaskId))
                    : "";
            }
            activeCanonicalJson = canonical;
            baseProvenanceSummary = $"Direct Canonical JSON | File: {Path.GetFileName(canonicalJsonPath)} | Length: {canonical.Length} chars";
            ProvenanceSummary = baseProvenanceSummary;
            StatusText = "已加载规范 F1 JSON 输入，点击“运行只读分析”生成多里程碑报告。";
            ReportStatus = "Ready";
            DiagnosticText = "规范输入已就绪。";
        }
        catch (Exception ex)
        {
            if (gen != Interlocked.Read(ref sourceGeneration)) return;
            baseProvenanceSummary = $"Direct Canonical JSON | File: {Path.GetFileName(canonicalJsonPath)} | 加载失败";
            ProvenanceSummary = baseProvenanceSummary;
            ErrorText = ex.Message;
            ReportStatus = "Rejected";
            DiagnosticText = ex.Message;
            StatusText = "加载规范 JSON 失败：" + ex.Message;
        }
        finally { IsBusy = false; }
    }

    public void RunReport()
    {
        ErrorText = null;
        ProvenanceSummary = baseProvenanceSummary;
        ClearReportOutput("Empty", "尚未运行分析。");

        if (string.IsNullOrWhiteSpace(activeCanonicalJson))
        {
            ReportStatus = "NoInput";
            DiagnosticText = "未选中 F1 快照或规范 F1 JSON 输入。";
            StatusText = "无法分析：没有可用的规范 F1 输入。";
            return;
        }

        if (!int.TryParse(SecondsPerWorkingDayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int spwd) ||
            !long.TryParse(NearThresholdSecondsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long nearSec) ||
            !int.TryParse(MaxPathsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxPaths))
        {
            ErrorText = "SecondsPerWorkingDay, NearThresholdSeconds 和 MaxPaths 必须为整数。";
            ReportStatus = "Rejected";
            DiagnosticText = "P2C_REPORT_OPTIONS: SecondsPerWorkingDay, NearThresholdSeconds 和 MaxPaths 必须为整数。";
            StatusText = "参数格式无效。";
            return;
        }

        FinishTarget[]? targets = null;
        if (!string.IsNullOrWhiteSpace(TargetTaskIdsText))
        {
            var ids = TargetTaskIdsText
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();
            if (ids.Length > 0)
                targets = ids.Select(id => new FinishTarget(id)).ToArray();
        }

        var options = new MilestoneReportOptions(spwd, nearSec, maxPaths, 8192, targets);
        var report = MilestoneRiskReport.Analyze(activeCanonicalJson, options);

        ReportStatus = report.Status;
        DiagnosticText = string.IsNullOrWhiteSpace(report.Diagnostic)
            ? (report.Status == "Computed" ? "计算完成，无阻断诊断。" : report.Status)
            : $"{report.Diagnostic}: {report.Detail}";

        if (report.Status != "Computed")
        {
            ProvenanceSummary = baseProvenanceSummary;
            RawReportJson = null;
            if (report.Status is "Rejected" or "Blocked")
                ErrorText = DiagnosticText;
            StatusText = $"只读分析未计算：状态 {report.Status}（{DiagnosticText}）。";
            return;
        }

        if (SelectedF1Snapshot is { } snap)
        {
            ProvenanceSummary = FormatSnapshotProvenance(snap) +
                $"\nReport InputOverlaySha256: {report.InputOverlaySha256 ?? "null"}\nReport CoreOutputHash: {report.CoreOutputHash ?? "null"}";
        }
        else
        {
            ProvenanceSummary = $"{baseProvenanceSummary}\nReport InputOverlaySha256: {report.InputOverlaySha256 ?? "null"}\nReport CoreOutputHash: {report.CoreOutputHash ?? "null"}";
        }

        foreach (var m in report.Milestones)
        {
            string contract = FormatVariance(m.Variances, "Contract");
            string approved = FormatVariance(m.Variances, "ApprovedImplementation");
            string internalV = FormatVariance(m.Variances, "Internal");
            string linksText = m.DrivingLinks.Count == 0
                ? "无驱动连接"
                : string.Join("; ", m.DrivingLinks.Select(l => $"{l.From}->{l.To}(lag={l.LagSeconds}s,{l.LagCalendarId})@{l.Arrival:yyyy-MM-dd HH:mmzzz}"));
            string drivingText = FormatPaths(m.DrivingPaths, "驱动路径");
            string nearText = FormatPaths(m.NearPaths, "近似路径");
            string warnText = m.Warnings.Count == 0 ? "无" : string.Join(" | ", m.Warnings);

            Milestones.Add(new(
                m.TaskId,
                m.Kind,
                m.ForecastFinish.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
                m.CalendarId,
                contract,
                approved,
                internalV,
                linksText,
                drivingText,
                nearText,
                warnText));
        }

        if (Milestones.Count > 0) SelectedMilestone = Milestones[0];
        RawReportJson = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        StatusText = $"只读分析完成：状态 {report.Status}，里程碑/终点数量 {report.Milestones.Count}。";
    }

    private void ClearAll()
    {
        Interlocked.Increment(ref projectGeneration);
        activeDbPath = null;
        activeCanonicalJson = null;
        if (selectedProject is not null)
        {
            selectedProject = null;
            OnPropertyChanged(nameof(SelectedProject));
        }
        if (selectedF1Snapshot is not null)
        {
            selectedF1Snapshot = null;
            OnPropertyChanged(nameof(SelectedF1Snapshot));
        }
        Projects.Clear();
        F1Snapshots.Clear();
        ErrorText = null;
        baseProvenanceSummary = "无溯源信息。";
        ProvenanceSummary = baseProvenanceSummary;
        ClearReportOutput("Empty", "尚未运行分析。");
    }

    private void ClearReportOutput(string status, string diag)
    {
        Milestones.Clear();
        SelectedMilestone = null;
        RawReportJson = null;
        ReportStatus = status;
        DiagnosticText = diag;
    }

    private static string FormatSnapshotProvenance(F1WeeklySnapshotRecord snap) =>
        $"ProjectId: {snap.ProjectId:D} | V0VersionId: {snap.V0ScheduleVersionId:D} | Cycle {snap.CycleNumber}.Rev {snap.RevisionNumber}\n" +
        $"Cutoff: {snap.CutoffUtc:yyyy-MM-dd HH:mm:ss 'UTC'} | DataDate: {snap.DataDateUtc:yyyy-MM-dd HH:mm:ss 'UTC'} | Zone: {snap.TimeZoneId} (+{snap.UtcOffsetMinutes}m)\n" +
        $"ApprovedBy: {snap.ApprovedBy} @ {snap.ApprovedAtUtc:yyyy-MM-dd HH:mm:ss 'UTC'} | Prior: {(snap.PriorF1SnapshotId.HasValue ? snap.PriorF1SnapshotId.Value.ToString("D") : "None")}\n" +
        $"Stored InputOverlaySha256: {snap.InputOverlaySha256}\nStored CoreOutputHash: {snap.CoreOutputHash}";

    private static string FormatVariance(IReadOnlyList<DateVariance> variances, string basis)
    {
        var v = variances.FirstOrDefault(x => x.Basis == basis);
        if (v is null) return "NotSupplied";
        if (v.State == "NotSupplied" || v.Target is null) return "NotSupplied (外部目标未提供)";
        return $"{v.State} | Target={v.Target:yyyy-MM-dd HH:mmzzz} | CalDays={v.CalendarDays} | WorkDays={v.WorkingDays} ({v.WorkingSeconds}s)";
    }

    private static string FormatPaths(PathDisplay display, string label)
    {
        string trunc = display.Truncated ? $" [截断: 已达上限, Steps={display.SearchSteps}]" : $" [Steps={display.SearchSteps}]";
        if (display.Paths.Count == 0) return $"{label}: 无{trunc}";
        return $"{label}{trunc}: " + string.Join(" || ",
            display.Paths.Select(p => $"{string.Join(" -> ", p.TaskIds)} (Finish={p.ChainFinish:yyyy-MM-dd HH:mmzzz}, Gap={p.GapSeconds}s)"));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
