using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ScheduleDesk.Application;

public readonly record struct CommitmentId(Guid Value);
public readonly record struct ProgressReportId(Guid Value);

public enum ProgressReportStatus { Draft, Submitted, Verified, Confirmed, Frozen }
public enum ProgressPercentSource { QuantityBased, ManualReported, Unverified }

/// <summary>Week-one execution promise, separate from CPM schedule dates and values.</summary>
public sealed record RollingTaskCommitment(
    CommitmentId Id,
    RollingTaskId RollingTaskId,
    string ResponsibleUnit,
    string ResponsiblePerson,
    DateOnly PlannedWorkDate,
    decimal PlannedQuantity,
    decimal WeeklyCommitmentQuantity,
    string Unit,
    string CommitmentStatus,
    string? IncompleteReason,
    Guid? RelatedScheduleTaskId,
    Guid? RelatedWorkPackageTaskId,
    string RelatedWorkPackageLabel)
{
    public string PlannedWorkDateLabel => PlannedWorkDate.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
    public string PlannedQuantityLabel => $"{PlannedQuantity:0.##} {Unit}";
    public string WeeklyCommitmentQuantityLabel => $"{WeeklyCommitmentQuantity:0.##} {Unit}";
    public string WeeklyCommitmentDisplayLabel => $"本周目标：{WeeklyCommitmentQuantityLabel}";
    public string RollingTaskIdLabel => $"RollingTaskId · {RollingTaskId.Value.ToString("N")[^8..]}";
    public string RollingTaskIdToolTip => $"RollingTaskId：{RollingTaskId.Value:D}";
    public string CommitmentIdLabel => $"承诺ID · {Id.Value.ToString("N")[^8..]}";
    public string CommitmentIdToolTip => $"CommitmentId：{Id.Value:D}";
}

public interface IRollingCommitmentReader
{
    IReadOnlyList<RollingTaskCommitment> ReadCommitments(Guid projectId);
}

public sealed class MockRollingCommitmentReader : IRollingCommitmentReader
{
    private static readonly IReadOnlyList<RollingTaskCommitment> Commitments = Create();
    public IReadOnlyList<RollingTaskCommitment> ReadCommitments(Guid projectId) => Commitments;

    private static IReadOnlyList<RollingTaskCommitment> Create()
    {
        var rollingTasks = new MockRollingPlanReader().ReadTasks(Guid.Empty).ToDictionary(t => t.Id);
        var scheduleTasks = new MockScheduleReader().ReadTasks(Guid.Empty).ToDictionary(t => t.Id.Value);
        RollingTaskId rolling(int id) => rollingTasks.Keys.Single(k => k.Value == Guid.Parse($"c4000000-0000-4000-8000-{id:X12}"));
        CommitmentId id(int value) => new(Guid.Parse($"c4200000-0000-4000-8000-{value:X12}"));
        RollingTaskCommitment Build(int key, int taskNumber, string unit, decimal total, decimal weekly, string responsible, string person, string state, string? reason)
        {
            var rollingTask = rollingTasks[rolling(taskNumber)];
            var scheduleId = rollingTask.RelatedScheduleTaskId?.Value;
            Guid? packageId = null;
            var packageLabel = scheduleId is null ? "未关联主计划工作包" : "上级工作包未录入";
            if (scheduleId is { } scheduleKey && scheduleTasks.TryGetValue(scheduleKey, out var scheduleTask) && scheduleTask.ParentId is { } parent && scheduleTasks.TryGetValue(parent.Value, out var package))
            {
                packageId = package.Id.Value;
                packageLabel = $"{package.WbsCode} · {package.Name}";
            }
            return new(id(key), rollingTask.Id, responsible, person, rollingTask.WeekNumber == 1
                ? DateOnly.FromDateTime(rollingTask.StartDayOffset == 0 ? new DateTime(2026, 10, 19) : new DateTime(2026, 10, 19).AddDays(rollingTask.StartDayOffset))
                : new(2026, 10, 19), total, weekly, unit, state, reason, scheduleId, packageId, packageLabel);
        }
        return Array.AsReadOnly(new[]
        {
            Build(1,1,"吨",40m,12m,"钢结构班组","李班长","本周承诺 · 进行中","起重许可与安全条件尚待核验，现场状态冲突待确认。"),
            Build(2,2,"米",120m,30m,"机电班组","王工","本周承诺 · 已确认","暂无"),
            Build(3,3,"检查点",24m,6m,"质量管理组","赵质检","本周承诺 · 待反馈","检查记录待补齐；不是正式验收结论。")
        });
    }
}

/// <summary>Read-only Mock field feedback; never writes CPM progress or formal project records.</summary>
public sealed record RollingProgressReport(
    ProgressReportId Id,
    RollingTaskId RollingTaskId,
    Guid? RelatedScheduleTaskId,
    DateOnly ActualWorkDate,
    DateTimeOffset ReportedAt,
    decimal DailyQuantity,
    decimal CumulativeQuantity,
    string Unit,
    decimal CompletionPercent,
    ProgressPercentSource PercentSource,
    string PercentConfidence,
    string WorkDescription,
    string? VarianceReason,
    string Reporter,
    string? EvidenceReference,
    ProgressReportStatus Status,
    DateTimeOffset? StatusRecordedAt,
    string? StatusBy,
    bool IsMock);

public interface IRollingProgressReportReader
{
    IReadOnlyList<RollingProgressReport> ReadReports(Guid projectId);
}

public sealed class MockRollingProgressReportReader : IRollingProgressReportReader
{
    private static readonly IReadOnlyList<RollingProgressReport> Reports = Create();
    public IReadOnlyList<RollingProgressReport> ReadReports(Guid projectId) => Reports;

    private static IReadOnlyList<RollingProgressReport> Create()
    {
        var commitments = new MockRollingCommitmentReader().ReadCommitments(Guid.Empty).ToDictionary(c => c.RollingTaskId);
        RollingTaskId task(int value) => commitments.Keys.Single(k => k.Value == Guid.Parse($"c4000000-0000-4000-8000-{value:X12}"));
        ProgressReportId id(int value) => new(Guid.Parse($"c4300000-0000-4000-8000-{value:X12}"));
        RollingProgressReport Make(int key, int taskNo, int actualDay, int reportDay, int hour, decimal daily, decimal cumulative, decimal percent,
            string description, string? variance, string reporter, ProgressReportStatus status, string? statusBy)
        {
            var commitment = commitments[task(taskNo)];
            return new(id(key), commitment.RollingTaskId, commitment.RelatedScheduleTaskId, new(2026, 10, actualDay),
                new DateTimeOffset(2026, 10, reportDay, hour, 0, 0, TimeSpan.FromHours(8)), daily, cumulative,
                commitment.Unit, percent, ProgressPercentSource.QuantityBased, "Mock工程量口径 · 仅演示，不代表经核验实绩",
                description, variance, reporter, $"MOCK-PHOTO-REF-{key:000}", status,
                status == ProgressReportStatus.Draft ? null : new DateTimeOffset(2026, 10, reportDay, hour + 1, 0, 0, TimeSpan.FromHours(8)), statusBy, true);
        }
        return Array.AsReadOnly(new[]
        {
            Make(1,1,21,21,18,3m,13m,32.5m,"A区钢柱吊装与临时固定。",null,"李班长",ProgressReportStatus.Draft,null),
            Make(2,1,22,22,17,5m,18m,45m,"完成A区钢柱与支撑安装作业。",null,"李班长",ProgressReportStatus.Submitted,null),
            Make(3,1,22,23,18,5m,18m,45m,"演示核验记录；不改变CPM活动完成率。",null,"李班长",ProgressReportStatus.Verified,"质量员（Mock）"),
            Make(4,2,22,22,16,7m,7m,5.8m,"桥架支吊架分区安装。","B区接口等待协调。","王工",ProgressReportStatus.Confirmed,"施工负责人（Mock）"),
            Make(5,3,22,22,17,1m,4m,16.7m,"抽样检查养护点位并记录。","其余检查点待复核。","赵质检",ProgressReportStatus.Frozen,"演示管理员（Mock）")
        });
    }
}

public sealed class RollingProgressReportItemViewModel(RollingProgressReport report)
{
    public ProgressReportId Id => report.Id;
    public RollingTaskId RollingTaskId => report.RollingTaskId;
    public Guid? RelatedScheduleTaskId => report.RelatedScheduleTaskId;
    public DateOnly ActualWorkDate => report.ActualWorkDate;
    public string ActualWorkDateLabel => ActualWorkDate.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
    public DateTimeOffset ReportedAt => report.ReportedAt;
    public string ReportedAtLabel => ReportedAt.ToString("yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture);
    public decimal DailyQuantity => report.DailyQuantity;
    public decimal CumulativeQuantity => report.CumulativeQuantity;
    public string Unit => report.Unit;
    public string QuantitySummaryLabel => $"{DailyQuantity:0.##} / {CumulativeQuantity:0.##} {Unit}";
    public string ProgressReportIdLabel => $"ProgressReportId · {Id.Value.ToString("N")[^8..]}";
    public string ProgressReportIdToolTip => $"ProgressReportId：{Id.Value:D}";
    public decimal CompletionPercent => report.CompletionPercent;
    public string CompletionPercentLabel => $"{CompletionPercent:0.##}%";
    public ProgressPercentSource PercentSource => report.PercentSource;
    public string PercentSourceLabel => PercentSource switch
    {
        ProgressPercentSource.QuantityBased => "工程量折算（Mock）",
        ProgressPercentSource.ManualReported => "人工填报（待核验）",
        _ => "来源未核实"
    };
    public string PercentConfidence => report.PercentConfidence;
    public string WorkDescription => report.WorkDescription;
    public string? VarianceReason => report.VarianceReason;
    public string Reporter => report.Reporter;
    public string? EvidenceReference => report.EvidenceReference;
    public ProgressReportStatus Status => report.Status;
    public string StatusLabel => Status switch
    {
        ProgressReportStatus.Draft => "草稿",
        ProgressReportStatus.Submitted => "已提交 · Mock",
        ProgressReportStatus.Verified => "已核验 · Mock",
        ProgressReportStatus.Confirmed => "已确认 · Mock",
        _ => "已冻结 · Mock"
    };
    public DateTimeOffset? StatusRecordedAt => report.StatusRecordedAt;
    public string StatusTimeLabel => StatusRecordedAt?.ToString("yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture) ?? "状态时间待核实";
    public string TimeSummaryLabel => $"施工日 {ActualWorkDateLabel} · 填报 {ReportedAtLabel} · 状态时间 {StatusTimeLabel}";
    public string? StatusBy => report.StatusBy;
    public bool IsMock => report.IsMock;
}

public sealed class TemporaryProgressEntryViewModel : INotifyPropertyChanged
{
    private string actualWorkDate = "2026-10-23";
    private string reportDate = "2026-10-23";
    private string dailyQuantity = "";
    private string cumulativeQuantity = "";
    private string completionPercent = "";
    private string workDescription = "";
    private string varianceReason = "";
    private string reporter = "";
    private string? evidenceReference;
    private string statusLabel = "未创建临时填报";
    private string validationLabel = "输入日期、工程量、累计量与完成百分比后验证。";
    private bool hasValidationErrors;
    private readonly decimal plannedQuantity;
    private readonly string unit;
    public event PropertyChangedEventHandler? PropertyChanged;

    public TemporaryProgressEntryViewModel(RollingTaskCommitment commitment)
    {
        RollingTaskId = commitment.RollingTaskId;
        PlannedQuantity = commitment.PlannedQuantity;
        WeeklyCommitmentQuantity = commitment.WeeklyCommitmentQuantity;
        plannedQuantity = commitment.PlannedQuantity;
        unit = commitment.Unit;
        ProgressReportId = new(Guid.NewGuid());
        Validate();
    }

    public RollingTaskId RollingTaskId { get; }
    public ProgressReportId ProgressReportId { get; }
    public string ProgressReportIdLabel => $"临时报告身份：{ProgressReportId.Value:D}";
    public decimal PlannedQuantity { get; }
    public decimal WeeklyCommitmentQuantity { get; }
    public string Unit => unit;
    public string ActualWorkDate { get => actualWorkDate; set { if (Set(ref actualWorkDate, value)) Validate(); } }
    public string ReportDate { get => reportDate; set { if (Set(ref reportDate, value)) Validate(); } }
    public string DailyQuantity { get => dailyQuantity; set { if (Set(ref dailyQuantity, value)) Validate(); } }
    public string CumulativeQuantity { get => cumulativeQuantity; set { if (Set(ref cumulativeQuantity, value)) Validate(); } }
    public string CompletionPercent { get => completionPercent; set { if (Set(ref completionPercent, value)) Validate(); } }
    public string WorkDescription { get => workDescription; set => Set(ref workDescription, value); }
    public string VarianceReason { get => varianceReason; set => Set(ref varianceReason, value); }
    public string Reporter { get => reporter; set => Set(ref reporter, value); }
    public string? EvidenceReference { get => evidenceReference; set => Set(ref evidenceReference, value); }
    public string StatusLabel { get => statusLabel; private set => Set(ref statusLabel, value); }
    public string ValidationLabel { get => validationLabel; private set => Set(ref validationLabel, value); }
    public bool HasValidationErrors { get => hasValidationErrors; private set => Set(ref hasValidationErrors, value); }
    public bool CanSimulateSubmit => !HasValidationErrors;
    public string PercentProvenanceLabel => "完成百分比为人工填报来源，未用工期完成率代替；在缺少计量核验前可信度待核实。";

    public void SaveDraft() { Validate(); StatusLabel = "临时草稿 · 仅保存在当前窗口内存"; }
    public bool SimulateSubmit()
    {
        Validate();
        if (HasValidationErrors) return false;
        StatusLabel = "模拟已提交 · 未持久化 / 未审批";
        return true;
    }

    private void Validate()
    {
        var errors = new List<string>();
        if (!DateOnly.TryParseExact(actualWorkDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) errors.Add("实际施工日期格式无效");
        if (!DateOnly.TryParseExact(reportDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var report)) errors.Add("填报日期格式无效");
        else if (DateOnly.TryParseExact(actualWorkDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var work) && work > report) errors.Add("实际施工日期不能晚于填报日期");
        if (!TryDecimal(dailyQuantity, out var daily) || daily < 0) errors.Add("当日工程量须为非负数");
        if (!TryDecimal(cumulativeQuantity, out var cumulative) || cumulative < 0) errors.Add("累计工程量须为非负数");
        if (!TryDecimal(completionPercent, out var percent) || percent is < 0 or > 100) errors.Add("完成百分比须在 0–100% 范围内");
        if (TryDecimal(dailyQuantity, out daily) && TryDecimal(cumulativeQuantity, out cumulative))
        {
            if (cumulative < daily) errors.Add("累计工程量不得小于当日完成量");
            if (cumulative > plannedQuantity) errors.Add($"累计工程量超过计划总量 {plannedQuantity:0.##} {unit}");
        }
        HasValidationErrors = errors.Count > 0;
        Notify(nameof(CanSimulateSubmit));
        ValidationLabel = HasValidationErrors ? string.Join("；", errors) : "数据校验通过 · 工程量与人工填报百分比来源分列展示";
        Notify(nameof(PercentProvenanceLabel));
    }

    private static bool TryDecimal(string value, out decimal result) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out result) ||
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out result);
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(name); return true;
    }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class RollingExecutionConflictViewModel(RollingTaskCardViewModel task, IReadOnlyList<RollingConstraintItemViewModel> blockers)
{
    public RollingTaskId RollingTaskId => task.Id;
    public string TaskName => task.Name;
    public string StatusLabel => task.StatusLabel;
    public IReadOnlyList<RollingConstraintItemViewModel> BlockingConditions => blockers;
    public bool HasConflict => task.Status == RollingExecutionStatus.InProgress && blockers.Count > 0;
    public string SeverityLabel => HasConflict ? "待核实的状态冲突" : "未发现当前状态冲突";
    public string AssessmentLabel => HasConflict
        ? "任务当前显示执行中，但必须前置条件仍标记已确认阻断。现有 Mock 没有完整的状态变更时间线；仅提示待核实冲突，不推断某日发生违规，也不表示获准继续施工。"
        : "当前 Mock 状态与已配置阻断条件之间未发现冲突；这不构成开工许可。";
    public string TimeEvidenceLabel => "条件核验时间与填报时间分别显示；缺少冲突起止时间证据时不作历史结论。";
    public string FutureInterfaceLabel => "预留：人工复核、风险事件与整改闭环接口。";
}
