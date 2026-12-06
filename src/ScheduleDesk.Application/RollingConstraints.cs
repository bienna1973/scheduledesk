using System.Collections.ObjectModel;

namespace ScheduleDesk.Application;

public readonly record struct ConstraintId(Guid Value);

public enum RollingConstraintCategory
{
    DrawingsAndTechnicalDocuments,
    MaterialsAndEquipment,
    WorkfaceAndHandover,
    LaborAndSubcontractors,
    PlantAndMachinery,
    MethodSafetyAndQuality,
    InterfaceAndSiteConstraints
}

public enum RollingConstraintStatus { VerifiedSatisfied, Unverified, Issue, Blocked, NotApplicable }

/// <summary>Read-only condition fixture kept independent from rolling-task and CPM schedules.</summary>
public sealed record RollingConstraint(
    ConstraintId Id,
    RollingTaskId RollingTaskId,
    RollingConstraintCategory Category,
    string Name,
    bool IsRequired,
    RollingConstraintStatus Status,
    string ResponsibleParty,
    DateOnly PlannedReleaseDate,
    DateOnly? ActualReleaseDate,
    DateTimeOffset? VerifiedAt,
    string? VerifiedBy,
    string? IssueReason,
    string? HandlingNotes,
    string? EvidenceReference,
    Guid? RelatedScheduleTaskId,
    bool IsCriticalGate,
    Guid? RelatedWorkPackageTaskId = null,
    string? RelatedWorkPackageLabel = null);

public interface IRollingConstraintReader
{
    IReadOnlyList<RollingConstraint> ReadConstraints(Guid projectId);
}

public sealed class MockRollingConstraintReader : IRollingConstraintReader
{
    private static readonly IReadOnlyList<RollingConstraint> Constraints = Create();

    public IReadOnlyList<RollingConstraint> ReadConstraints(Guid projectId) => Constraints;

    private static IReadOnlyList<RollingConstraint> Create()
    {
        var tasks = new MockRollingPlanReader().ReadTasks(Guid.Empty).ToDictionary(t => t.Id);
        RollingTaskId task(int id) => tasks.Keys.Single(k => k.Value == Guid.Parse($"c4000000-0000-4000-8000-{id:X12}"));
        ConstraintId id(int value) => new(Guid.Parse($"c4100000-0000-4000-8000-{value:X12}"));
        var rows = new[]
        {
            new RollingConstraint(id(1),task(1),RollingConstraintCategory.DrawingsAndTechnicalDocuments,"吊装施工图与技术交底",true,RollingConstraintStatus.VerifiedSatisfied,"技术负责人",new(2026,10,22),new(2026,10,21),DateTimeOffset.Parse("2026-10-21T16:00:00+08:00"),"技术组",null,"Mock核验记录已登记。","MOCK-EVIDENCE-001",null,false),
            new RollingConstraint(id(2),task(1),RollingConstraintCategory.WorkfaceAndHandover,"A区吊装作业面移交",true,RollingConstraintStatus.Unverified,"土建协调组",new(2026,10,23),null,null,null,"待与土建班组确认临边防护及作业面交接。","计划班前复核。",null,null,false),
            new RollingConstraint(id(3),task(1),RollingConstraintCategory.MethodSafetyAndQuality,"起重作业许可与安全条件",true,RollingConstraintStatus.Blocked,"安全管理组",new(2026,10,23),null,null,null,"吊装许可及专项安全条件尚未确认。","必须完成现场核验后方可解除演示阻断。",null,null,true),
            new RollingConstraint(id(4),task(2),RollingConstraintCategory.DrawingsAndTechnicalDocuments,"综合管线标高协调图",true,RollingConstraintStatus.VerifiedSatisfied,"机电技术组",new(2026,10,22),new(2026,10,22),DateTimeOffset.Parse("2026-10-22T10:00:00+08:00"),"机电工程师",null,"仅为Mock演示核验。",null,null,false),
            new RollingConstraint(id(5),task(2),RollingConstraintCategory.WorkfaceAndHandover,"B区一层作业面移交",true,RollingConstraintStatus.VerifiedSatisfied,"总包协调组",new(2026,10,22),new(2026,10,22),DateTimeOffset.Parse("2026-10-22T11:00:00+08:00"),"施工员",null,null,null,null,false),
            new RollingConstraint(id(6),task(3),RollingConstraintCategory.MethodSafetyAndQuality,"混凝土养护质量检查记录",true,RollingConstraintStatus.Issue,"质量管理组",new(2026,10,24),null,null,null,"Mock记录待补充，尚未确认为施工阻断。","安排复核并补录检查项。",null,null,false),
            new RollingConstraint(id(7),task(4),RollingConstraintCategory.MaterialsAndEquipment,"屋面板材料复验与进场验收",true,RollingConstraintStatus.Blocked,"材料设备组",new(2026,10,29),null,null,null,"材料复验资料未齐，演示状态为已确认阻断。","复验资料核对完成后再行核验。",null,null,false),
            new RollingConstraint(id(8),task(4),RollingConstraintCategory.MethodSafetyAndQuality,"高处作业安全防护条件",true,RollingConstraintStatus.Unverified,"安全管理组",new(2026,10,29),null,null,null,"需核查屋面临边防护。","安全条件不得由普通风险判断豁免。",null,null,true),
            new RollingConstraint(id(9),task(5),RollingConstraintCategory.InterfaceAndSiteConstraints,"桥架与设备接口协调",true,RollingConstraintStatus.Issue,"电气专业组",new(2026,10,30),null,null,null,"接口尺寸仍需专业间复核。","列入下周协调会。",null,null,false),
            new RollingConstraint(id(10),task(6),RollingConstraintCategory.MethodSafetyAndQuality,"浇筑前模板钢筋及预埋验收",true,RollingConstraintStatus.Unverified,"质量管理组",new(2026,10,31),null,null,null,"尚未核验，不视为满足。","按既有质量程序准备检查。",null,null,true),
            new RollingConstraint(id(11),task(7),RollingConstraintCategory.LaborAndSubcontractors,"消防专业班组到岗确认",true,RollingConstraintStatus.Unverified,"消防分包单位",new(2026,11,5),null,null,null,"待确认人员安排。",null,null,null,false),
            new RollingConstraint(id(12),task(7),RollingConstraintCategory.WorkfaceAndHandover,"吊顶内交叉作业移交",true,RollingConstraintStatus.Issue,"总包协调组",new(2026,11,5),null,null,null,"潜在交叉作业冲突，尚未确认为阻断。","协调各专业施工窗口。",null,null,false),
            new RollingConstraint(id(13),task(8),RollingConstraintCategory.PlantAndMachinery,"材料吊装设备与通道准备",true,RollingConstraintStatus.Unverified,"机械设备组",new(2026,11,7),null,null,null,"需提前确认吊装设备和通道。",null,null,null,false),
            new RollingConstraint(id(14),task(8),RollingConstraintCategory.InterfaceAndSiteConstraints,"屋面材料进场窗口协调",true,RollingConstraintStatus.Blocked,"施工协调组",new(2026,11,7),null,null,null,"进场窗口与其他专业存在潜在冲突，需人工协调。","此为Mock阻断，不调整主计划。",null,null,false),
            new RollingConstraint(id(15),task(9),RollingConstraintCategory.DrawingsAndTechnicalDocuments,"系统调试方案及接口清单",true,RollingConstraintStatus.VerifiedSatisfied,"调试协调组",new(2026,11,9),new(2026,11,8),DateTimeOffset.Parse("2026-11-08T15:00:00+08:00"),"调试工程师",null,"演示资料核验。",null,null,false),
            new RollingConstraint(id(16),task(9),RollingConstraintCategory.MaterialsAndEquipment,"专用测试仪器",false,RollingConstraintStatus.NotApplicable,"调试协调组",new(2026,11,10),null,null,null,"当前演示任务不适用。",null,null,null,false),
            new RollingConstraint(id(17),task(10),RollingConstraintCategory.InterfaceAndSiteConstraints,"堆场与吊装通道冲突复核",true,RollingConstraintStatus.Blocked,"施工协调组",new(2026,11,8),null,null,null,"现场演示项存在通道占用阻断。","该执行任务未关联主计划。",null,null,false)
        };
        if (rows.Select(r => r.Id).Distinct().Count() != rows.Length || rows.Any(r => !tasks.ContainsKey(r.RollingTaskId)))
            throw new InvalidOperationException("Mock construction constraints must have unique IDs and valid rolling task references.");
        var scheduleTasks = new MockScheduleReader().ReadTasks(Guid.Empty).ToDictionary(t => t.Id.Value);
        var withScheduleReferences = rows.Select(row =>
        {
            var scheduleId = tasks[row.RollingTaskId].RelatedScheduleTaskId?.Value;
            Guid? packageId = null;
            var packageLabel = scheduleId is null ? "未关联主计划工作包" : "上级工作包未录入";
            if (scheduleId is { } id && scheduleTasks.TryGetValue(id, out var scheduleTask) && scheduleTask.ParentId is { } parentId && scheduleTasks.TryGetValue(parentId.Value, out var package))
            {
                packageId = package.Id.Value;
                packageLabel = $"{package.WbsCode} · {package.Name}";
            }
            return row with { RelatedScheduleTaskId = scheduleId, RelatedWorkPackageTaskId = packageId, RelatedWorkPackageLabel = packageLabel };
        }).ToArray();
        return Array.AsReadOnly(withScheduleReferences);
    }
}

public sealed class RollingConstraintItemViewModel(RollingConstraint constraint)
{
    public ConstraintId Id => constraint.Id;
    public RollingTaskId RollingTaskId => constraint.RollingTaskId;
    public RollingConstraintCategory Category => constraint.Category;
    public string CategoryLabel => Category switch
    {
        RollingConstraintCategory.DrawingsAndTechnicalDocuments => "图纸与技术文件",
        RollingConstraintCategory.MaterialsAndEquipment => "材料与设备",
        RollingConstraintCategory.WorkfaceAndHandover => "工作面与工序移交",
        RollingConstraintCategory.LaborAndSubcontractors => "劳动力与专业分包",
        RollingConstraintCategory.PlantAndMachinery => "施工机械设备",
        RollingConstraintCategory.MethodSafetyAndQuality => "方案、安全与质量",
        _ => "专业接口与现场约束"
    };
    public string Name => constraint.Name;
    public bool IsRequired => constraint.IsRequired;
    public bool IsCriticalGate => constraint.IsCriticalGate;
    public bool IsReliablySatisfied => Status == RollingConstraintStatus.VerifiedSatisfied && VerifiedAt is not null && !string.IsNullOrWhiteSpace(VerifiedBy);
    public bool IsCriticalBlocker => IsCriticalGate && Status == RollingConstraintStatus.Blocked;
    public RollingConstraintStatus Status => constraint.Status;
    public string StatusKey => Status.ToString();
    public string StatusLabel => Status switch
    {
        RollingConstraintStatus.VerifiedSatisfied => "已核验满足",
        RollingConstraintStatus.Unverified => "尚未核验",
        RollingConstraintStatus.Issue => "存在问题 · 未确认为阻断",
        RollingConstraintStatus.Blocked => "已确认阻断",
        _ => "不适用"
    };
    public string ResponsibleParty => constraint.ResponsibleParty;
    public DateOnly PlannedReleaseDate => constraint.PlannedReleaseDate;
    public string PlannedReleaseLabel => $"计划解除 {PlannedReleaseDate:yyyy.MM.dd}";
    public DateOnly? ActualReleaseDate => constraint.ActualReleaseDate;
    public DateTimeOffset? VerifiedAt => constraint.VerifiedAt;
    public string? VerifiedBy => constraint.VerifiedBy;
    public string? IssueReason => constraint.IssueReason;
    public string? HandlingNotes => constraint.HandlingNotes;
    public string? EvidenceReference => constraint.EvidenceReference;
    public Guid? RelatedScheduleTaskId => constraint.RelatedScheduleTaskId;
    public Guid? RelatedWorkPackageTaskId => constraint.RelatedWorkPackageTaskId;
    public string RelatedWorkPackageLabel => constraint.RelatedWorkPackageLabel ?? "上级工作包未录入";
    public string RequiredLabel => IsRequired ? "必须前置" : "非必须";
    public string CriticalLabel => IsCriticalBlocker ? "安全 / 质量 / 许可强制门槛 · 阻断" : string.Empty;
    public string VerificationLabel => IsReliablySatisfied
        ? $"核验 {VerifiedAt:yyyy.MM.dd HH:mm} · {VerifiedBy} · 实际解除 {ActualReleaseDate?.ToString("yyyy.MM.dd") ?? "未录入"}"
        : ActualReleaseDate is { } released ? $"实际解除 {released:yyyy.MM.dd} · 状态仍需核验" : string.Empty;
    public string StatusTimeEvidenceLabel => VerifiedAt is { } time ? $"核验时间 {time:yyyy.MM.dd HH:mm} · {VerifiedBy}" : "条件状态时间线未录入";
    public string EvidenceLabel => string.IsNullOrWhiteSpace(EvidenceReference) ? string.Empty : $"证据引用 {EvidenceReference}";
    public string DetailsLabel => string.Join("　", new[] { $"上级工作包 {RelatedWorkPackageLabel}", IssueReason, HandlingNotes, VerificationLabel, EvidenceLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
