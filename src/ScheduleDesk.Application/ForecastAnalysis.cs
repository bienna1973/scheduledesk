using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public sealed record ForecastMilestoneId(Guid Value);
public sealed record ForecastMilestoneSnapshot(
    ForecastMilestoneId Id, TaskId? TaskId, string WbsCode, string Name,
    DateOnly? ContractDate, DateOnly? ControlDate, DateOnly? F1Date, DateOnly? F2Date,
    string Source, string Confidence);
public sealed record ForecastScenarioId(Guid Value);
public sealed record ForecastResourceDemandSnapshot(
    Guid Id, ForecastScenarioId ScenarioId, Guid ResourceId, string ResourceName, string TradeOrArea,
    DateOnly StartDate, DateOnly EndDate, decimal? Quantity, string Unit, string Source);
public sealed record ForecastResourceSupplySnapshot(
    Guid Id, ForecastScenarioId ScenarioId, Guid ResourceId, string ResourceName, string TradeOrArea,
    DateOnly StartDate, DateOnly EndDate, decimal? DeclaredQuantity, decimal? LockedQuantity,
    decimal? ArrivedQuantity, decimal? SimulatedCapability, string Unit, string ReportingParty, string Source, string VerificationStatus);
public sealed record ForecastCostItemSnapshot(
    Guid Id, ForecastScenarioId ScenarioId, string Category, decimal? Amount, string Currency,
    string PricingBasis, string Source, string VerificationStatus);
public sealed record ForecastConstraintSnapshot(
    Guid Id, ForecastScenarioId ScenarioId, string Name, string Category, string Status,
    bool IsMandatory, DateOnly? ValidFrom, DateOnly? ValidTo, DateTimeOffset? CheckedAt,
    string VerificationStatus, string Description, string Source);
public sealed record ForecastDriverId(Guid Value);
public sealed record ForecastCorrectionMeasureSnapshot(
    string Action, string Purpose, string ResponsibleParty,
    IReadOnlyList<Guid> ResourceIds, IReadOnlyList<Guid> CostItemIds,
    IReadOnlyList<Guid> RequiredConstraintIds);
public sealed record ForecastDriverSnapshot(
    ForecastDriverId Id, ForecastScenarioId ScenarioId, string Name, string Category,
    string CauseDescription, TaskId? TaskId, ForecastMilestoneId? MilestoneId,
    Guid? ResourceId, Guid? ConstraintId, DateTimeOffset RecordedAt,
    string Source, string VerificationStatus, string ImpactDirection,
    string ImpactExplanation, bool EvidenceSufficientForActualImpact,
    ForecastCorrectionMeasureSnapshot Measure);
public sealed record ForecastRiskScenarioId(Guid Value);
public sealed record ForecastRiskSnapshot(
    ForecastRiskScenarioId Id, ForecastScenarioId ScenarioId, string Name, string Category,
    string TriggerCondition, string TimeWindow, TaskId? TaskId, ForecastMilestoneId? MilestoneId,
    ForecastDriverId? DriverId, Guid? ConstraintId, Guid? ResourceId, string Status,
    string VerificationStatus, string ResponsibleParty, string Response,
    int? AssumedImpactDays, string ImpactBasis, string Source);
public sealed record ForecastUncertaintySnapshot(
    ForecastScenarioId ScenarioId, DateOnly? OptimisticDate, DateOnly? BaseDate, DateOnly? PessimisticDate,
    string DataCompleteness, string CalculationStatus, string SourceVerificationStatus, string ConfidenceStatus);
public sealed record ForecastMilestoneProtectionSnapshot(
    ForecastScenarioId ScenarioId, ForecastMilestoneId MilestoneId, DateOnly? ContractDate,
    DateOnly? ControlDate, DateOnly? InternalTargetDate, int? AllocatedManagementReserveDays,
    string ReserveSource, string VerificationStatus);
public sealed record ForecastF2CandidateSnapshot(
    ForecastScenarioId Id, string Name, string Description, string F1SnapshotId,
    DateTimeOffset GeneratedAt, IReadOnlyList<string> Assumptions, string Source,
    IReadOnlyDictionary<ForecastMilestoneId, DateOnly?> MilestoneDates,
    string ApprovalStatus = "模拟试算、未批准",
    IReadOnlyList<ForecastResourceDemandSnapshot>? ResourceDemands = null,
    IReadOnlyList<ForecastResourceSupplySnapshot>? ResourceSupplies = null,
    IReadOnlyList<ForecastCostItemSnapshot>? Costs = null,
    IReadOnlyList<ForecastConstraintSnapshot>? Constraints = null,
    IReadOnlyList<ForecastDriverSnapshot>? Drivers = null,
    IReadOnlyList<ForecastRiskSnapshot>? Risks = null,
    ForecastUncertaintySnapshot? Uncertainty = null,
    IReadOnlyList<ForecastMilestoneProtectionSnapshot>? Protections = null);
public sealed record ForecastScenarioSnapshot(
    DateOnly DataDate, string V0Label, string? ApprovedVersionLabel,
    string ControlPlanLabel, string F1Label, DateOnly F1SnapshotDate,
    string F1GenerationStatus, string F2Label, DateOnly F2SnapshotDate,
    string F2GenerationStatus, IReadOnlyList<ForecastMilestoneSnapshot> Milestones,
    IReadOnlyList<ForecastF2CandidateSnapshot>? F2Candidates = null);

public interface IForecastScenarioReader
{
    ForecastScenarioSnapshot Read(ProjectContext project);
}

/// <summary>Explicit illustrative scenario dates; never reads or derives schedule dates.</summary>
public sealed class MockForecastScenarioReader : IForecastScenarioReader
{
    private static readonly Guid ProjectId = Guid.Parse("f9dbe0e5-5184-4fd2-9235-3b442f578300");
    private static TaskId Task(string suffix) => new(Guid.Parse("a1000000-0000-4000-8000-" + suffix.PadLeft(12, '0')));
    public ForecastScenarioSnapshot Read(ProjectContext project)
    {
        if (project.Id != ProjectId) throw new KeyNotFoundException("No mock forecast scenario exists for this project.");
        DateOnly? contractDate = null;
        var contractToken = project.ContractDate.Length >= 10 ? project.ContractDate[..10].Replace('.', '-') : string.Empty;
        if (DateOnly.TryParseExact(contractToken, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedContract)) contractDate = parsedContract;
        var milestones = new List<ForecastMilestoneSnapshot>
        {
            M("000000000001", "1.2.3", "主体结构验收节点", null, "2027-03-21", "2027-03-30", "2027-03-25", "演示情景快照；非已批准计划", "未核验Mock"),
            M("000000000002", "1.2.2.1", "钢结构安装完成", null, "2027-02-14", "2027-02-22", "2027-02-18", "演示情景快照；非已批准计划", "未核验Mock"),
            M("000000000003", "1.5.1", "联合系统调试完成", null, "2027-05-31", "2027-06-18", "2027-06-05", "演示情景快照；非已批准计划", "未核验Mock"),
            M("000000000004", "1.5.3", "竣工交付", contractDate, "2027-06-30", "2027-07-14", "2027-07-02", contractDate is null ? "项目上下文未提供可解析合同日期；其余为演示情景" : "合同日期来自项目上下文Mock；其余为演示情景", contractDate is null ? "合同日期无数据 / 情景未核验" : "合同Mock / 情景未核验"),
            M("000000000005", "1.1.2", "专项报审与确认", null, "2026-12-15", null, null, "仅控制计划演示日期；F1/F2无快照数据", "部分无数据")
        };
        var originalF2 = milestones.ToDictionary(m => m.Id, m => m.F2Date);
        var candidates = new[]
        {
            Candidate("c2000000-0000-4000-8000-000000000001", "Mock方案A · 原演示方案", "保留UI-05A已有F2演示日期。", originalF2, milestones, "沿用原演示日期，不代表措施效果。", 1),
            Candidate("c2000000-0000-4000-8000-000000000002", "Mock方案B · 工序协同情景", "演示关键节点提前的候选日期。", Shift(originalF2, 7), milestones, "假设专业交叉作业窗口已协调；日期调整为Mock示例。", 2),
            Candidate("c2000000-0000-4000-8000-000000000003", "Mock方案C · 分区组织情景", "演示部分节点改善且保留缺失数据。", Shift(originalF2, 12), milestones, "假设分区施工组织有利；日期调整为Mock示例，专项报审日期仍无数据。", 3)
        };
        return new(project.DataDate, $"{project.Version} · 原始基线", null,
            "演示控制计划 · Mock（非正式Vn）", "F1 · 周度模拟快照（Mock）", new(2026, 10, 23),
            "展示快照；未由CPM重算 / 未冻结", "F2 · 模拟纠偏方案（Mock）", new(2026, 10, 23),
            "候选演示情景；未批准 / 未发布", milestones, candidates);
    }
    private static ForecastF2CandidateSnapshot Candidate(string id, string name, string description,
        IReadOnlyDictionary<ForecastMilestoneId, DateOnly?> dates, IReadOnlyList<ForecastMilestoneSnapshot> milestones,
        string assumption, int variant)
    {
        var scenarioId = new ForecastScenarioId(Guid.Parse(id));
        var periodOneStart = new DateOnly(2027, 2, 1);
        var periodTwoStart = new DateOnly(2027, 2, 15);
        var demands = new List<ForecastResourceDemandSnapshot>();
        var supplies = new List<ForecastResourceSupplySnapshot>();
        AddResource(1, "钢筋工班组", "主体结构 · A区", periodOneStart, periodTwoStart.AddDays(-1), variant switch { 1 => 26m, 2 => 30m, _ => 22m }, "人", variant switch { 1 => 18m, 2 => 24m, _ => 20m }, variant switch { 1 => 32m, 2 => 34m, _ => 24m }, variant switch { 1 => 16m, 2 => 18m, _ => 12m }, variant switch { 1 => 12m, 2 => 14m, _ => 8m });
        AddResource(2, "履带吊（80t）", "钢结构 · 吊装区", periodTwoStart, new DateOnly(2027, 2, 28), variant == 2 ? 2m : 2m, "台", variant == 2 ? 2m : 1m, 2m, variant == 3 ? 1m : 1m, variant == 1 ? 0m : 1m);
        AddResource(3, "机电安装班组", "机电 · B区", periodTwoStart, new DateOnly(2027, 2, 28), variant switch { 1 => 20m, 2 => 24m, _ => 18m }, "人", variant switch { 1 => 22m, 2 => 20m, _ => 18m }, variant switch { 1 => 24m, 2 => 28m, _ => 20m }, variant switch { 1 => 14m, 2 => 16m, _ => 10m }, variant switch { 1 => 10m, 2 => 12m, _ => 8m });
        var costs = Costs(scenarioId, variant);
        var constraints = Constraints(scenarioId, variant);
        var drivers = Drivers(scenarioId, variant, dates, milestones, demands, costs, constraints);
        var f1Id = "f1000000-0000-4000-8000-000000000001";
        var generatedAt = new DateTimeOffset(2026, 10, 23, 9, 0, 0, TimeSpan.FromHours(8));
        var risks = Risks(scenarioId, variant, drivers, constraints, demands);
        var protections = milestones.Select(milestone => new ForecastMilestoneProtectionSnapshot(
            scenarioId, milestone.Id, milestone.ContractDate, milestone.ControlDate, null, null,
            "未配置管理时间储备；不从总浮时或合同日期推算", "未核验Mock" )).ToArray();
        return new(scenarioId, name, description, f1Id,
            generatedAt, [assumption, "资源能力与约束状态仅为同一Mock时间区间的情景假设。"],
            "ScheduleDesk显式Mock情景；非CPM计算", dates, "模拟试算、未批准", demands, supplies, costs, constraints, drivers,
            risks, new(scenarioId, null, null, null, "部分Mock数据；日期范围及风险概率未评估", "演示快照；未由CPM重算", "未核验Mock来源", "未评估"), protections);

        void AddResource(int resourceNo, string resource, string area, DateOnly start, DateOnly end,
            decimal demand, string unit, decimal capability, decimal declared, decimal locked, decimal arrived)
        {
            var resourceId = Guid.Parse($"d4000000-0000-4000-8000-{resourceNo:000000000000}");
            var key = $"{variant:0000}{resourceNo:00000000}";
            demands.Add(new(Guid.Parse("d5000000-0000-4000-8000-" + key), scenarioId, resourceId, resource, area, start, end, demand, unit, "Mock资源需求；候选方案假设"));
            var reportingParty = resourceNo switch { 1 => "主体劳务分包Mock申报", 2 => "机械租赁单位Mock申报", _ => "机电专业分包Mock申报" };
            supplies.Add(new(Guid.Parse("d6000000-0000-4000-8000-" + key), scenarioId, resourceId, resource, area, start, end, declared, locked, arrived, capability, unit, reportingParty, "Mock资源申报/锁定/到场分列；模拟能力非实测", "未核验Mock"));
        }
    }
    private static IReadOnlyList<ForecastRiskSnapshot> Risks(ForecastScenarioId scenario, int variant,
        IReadOnlyList<ForecastDriverSnapshot> drivers, IReadOnlyList<ForecastConstraintSnapshot> constraints,
        IReadOnlyList<ForecastResourceDemandSnapshot> demands)
    {
        var risk1 = new ForecastRiskSnapshot(
            new(Guid.Parse($"db000000-0000-4000-8000-{variant:0000}00000001")), scenario,
            "吊装许可窗口未落实", "安全许可 / 作业窗口",
            "吊装许可仍为阻断或缺少有效核验", "2027-02 Mock吊装区间",
            drivers.ElementAtOrDefault(0)?.TaskId, drivers.ElementAtOrDefault(0)?.MilestoneId,
            drivers.ElementAtOrDefault(0)?.Id, constraints.ElementAtOrDefault(0)?.Id,
            demands.FirstOrDefault(item => item.ResourceName.Contains("履带吊", StringComparison.Ordinal))?.ResourceId,
            constraints.ElementAtOrDefault(0)?.Status ?? "无数据", "未核验Mock风险记录", "总包安全协调Mock角色",
            "核实许可、作业窗口及安全门槛；强制阻断关闭前不具备已核验实施条件。",
            variant == 2 ? null : 5, variant == 2 ? "未提供影响天数假设" : "人工预设情景假设；未由CPM计算",
            "UI-05C-2显式Mock风险关联；与驱动因素及约束使用稳定身份关联");
        var risk2 = new ForecastRiskSnapshot(
            new(Guid.Parse($"db000000-0000-4000-8000-{variant:0000}00000002")), scenario,
            "钢结构与机电工作面交接", "工作面 / 专业交叉",
            "分区交接或同区作业时段未完成协调", "2027-02 Mock交叉作业区间",
            drivers.ElementAtOrDefault(1)?.TaskId, drivers.ElementAtOrDefault(1)?.MilestoneId,
            drivers.ElementAtOrDefault(1)?.Id, constraints.ElementAtOrDefault(1)?.Id,
            demands.FirstOrDefault(item => item.ResourceName.Contains("机电", StringComparison.Ordinal))?.ResourceId,
            constraints.ElementAtOrDefault(1)?.Status ?? "无数据", "待现场核验Mock", "总包现场协调Mock角色",
            "复核工序移交、空间占用和专业班组窗口；与许可风险可能并发，不叠加影响天数。",
            variant == 3 ? 3 : null, variant == 3 ? "人工预设情景假设；未由CPM计算" : "未提供影响天数假设",
            "UI-05C-2显式Mock风险关联；未按任务日期先后推断因果");
        return [risk1, risk2];
    }
    private static IReadOnlyList<ForecastDriverSnapshot> Drivers(ForecastScenarioId scenario, int variant,
        IReadOnlyDictionary<ForecastMilestoneId, DateOnly?> dates,
        IReadOnlyList<ForecastMilestoneSnapshot> milestones,
        IReadOnlyList<ForecastResourceDemandSnapshot> demands,
        IReadOnlyList<ForecastCostItemSnapshot> costs,
        IReadOnlyList<ForecastConstraintSnapshot> constraints)
    {
        // Explicit scenario links only; these are authored Mock chains, never inferred from date order.
        var steelMilestone = new ForecastMilestoneId(Guid.Parse("b2000000-0000-4000-8000-000000000002"));
        var structureMilestone = new ForecastMilestoneId(Guid.Parse("b2000000-0000-4000-8000-000000000001"));
        var steelTask = new TaskId(Guid.Parse("a1000000-0000-4000-8000-000000001221"));
        var structureTask = new TaskId(Guid.Parse("a1000000-0000-4000-8000-000000000123"));
        Guid Resource(int number) => demands.Single(item => item.ResourceId == Guid.Parse($"d4000000-0000-4000-8000-{number:000000000000}")).ResourceId;
        Guid Constraint(int number) => constraints.Single(item => item.Id.ToString().EndsWith($"{variant:0000}{number:00000000}", StringComparison.Ordinal)).Id;
        Guid Cost(int number) => costs.Single(item => item.Id.ToString().EndsWith($"{variant:0000}{number:00000000}", StringComparison.Ordinal)).Id;
        var measureA = new ForecastCorrectionMeasureSnapshot(
            variant switch { 1 => "协调吊装许可窗口并安排班组错峰", 2 => "按分区窗口组织吊装与专业穿插", _ => "提出分区吊装窗口与机电作业错峰" },
            "展示候选方案中人工预设的组织措施；未进行CPM效果试算。", "钢结构专业分包Mock协调",
            [Resource(1), Resource(2)], [Cost(2), Cost(3)], [Constraint(1)]);
        var measureB = new ForecastCorrectionMeasureSnapshot(
            variant switch { 1 => "协调机电班组与钢结构工作面移交", 2 => "分区交接并协调材料验收时点", _ => "错开机电班组与吊装区域作业窗口" },
            "用于说明方案假设的协同方向；工期改善未验证，因素影响不可相加。", "总包现场协调Mock角色",
            [Resource(3)], [Cost(1), Cost(4)], [Constraint(2)]);
        string DateAssumption(ForecastMilestoneId milestone)
        {
            var f1 = milestones.FirstOrDefault(item => item.Id == milestone)?.F1Date;
            var f2 = dates.TryGetValue(milestone, out var value) ? value : null;
            if (f1 is null || f2 is null) return "关联节点缺少F1或F2日期；日期差无数据。";
            var difference = f1.Value.DayNumber - f2.Value.DayNumber;
            return $"F1 {f1:yyyy-MM-dd} 与当前F2 {f2:yyyy-MM-dd} 的直接日期差（F1−F2，正数表示F2日期早于F1）为 {difference:+#;-#;0} 自然日；这是情景快照比较，不是该因素的贡献值。";
        }
        ForecastDriverSnapshot Create(int index, string name, string category, string cause,
            TaskId task, ForecastMilestoneId milestone, Guid resource, Guid constraint, ForecastCorrectionMeasureSnapshot measure) =>
            new(new ForecastDriverId(Guid.Parse($"da000000-0000-4000-8000-{variant:0000}{index:00000000}")), scenario,
                name, category, cause, task, milestone, resource, constraint,
                new DateTimeOffset(2026, 10, 22, 15, index, 0, TimeSpan.FromHours(8)),
                "ScheduleDesk UI-05C-1显式关联Mock记录；不是由任务日期顺序推导", "未核验Mock情景记录",
                "模拟影响推断：该因素可能与关联活动及节点变化有关；缺少CPM逻辑路径和时差依据，方向与实际影响未验证。", DateAssumption(milestone), false, measure);
        return [
            Create(1, "吊装许可与作业窗口", "安全许可 / 施工事件", constraints[0].Description, steelTask, steelMilestone, Resource(2), Constraint(1), measureA),
            Create(2, "钢结构与机电工作面交接", "工作面 / 专业穿插", constraints[1].Description, structureTask, structureMilestone, Resource(3), Constraint(2), measureB)
        ];
    }
    private static IReadOnlyList<ForecastCostItemSnapshot> Costs(ForecastScenarioId scenario, int variant)
    {
        var values = variant switch
        {
            1 => new decimal?[] { 185000, 80000, 96000, 150000, null },
            2 => new decimal?[] { 210000, 135000, 72000, 188000, 40000 },
            _ => new decimal?[] { 175000, 102000, null, 170000, 30000 }
        };
        var categories = new[] { "增加人工费", "机械设备投入", "夜间/延时作业", "专业分包与赶工", "其他直接措施" };
        return categories.Select((category, i) => new ForecastCostItemSnapshot(
            Guid.Parse($"d7000000-0000-4000-8000-{variant:0000}{i + 1:00000000}"), scenario, category, values[i], "CNY", "Mock情景增量；人民币元/本候选方案", "Mock成本假设；非合同结算", values[i] is null ? "未核算" : "未核验Mock估算")).ToArray();
    }
    private static IReadOnlyList<ForecastConstraintSnapshot> Constraints(ForecastScenarioId scenario, int variant)
    {
        var rows = variant switch
        {
            1 => new[] { ("钢结构吊装作业许可", "安全与许可", "已确认阻断", true, "吊装许可Mock记录为阻断，不能据此标记具备实施条件。"), ("钢结构吊装区工作面", "工作面", "存在风险或资源冲突", false, "与机电班组区域穿插需现场核验。"), ("施工图及技术交底", "图纸与技术", "尚未核验", false, "无有效核验时间记录。") },
            2 => new[] { ("钢结构吊装作业许可", "安全与许可", "尚未核验", true, "未提供许可核验记录。"), ("钢结构吊装区工作面", "工作面", "已核验满足", false, "Mock记录显示计划区间可用；非实地核验。"), ("材料设备进场验收", "材料设备", "存在风险或资源冲突", false, "资源申报数量与模拟能力需再次核实。") },
            _ => new[] { ("钢结构吊装作业许可", "安全与许可", "已确认阻断", true, "吊装许可Mock记录为阻断，不能据此标记具备实施条件。"), ("吊装区与机电作业面", "工作面", "存在风险或资源冲突", false, "存在空间交叉情景，需人工核验。"), ("材料设备进场验收", "材料设备", "不适用", false, "此演示情景未配置适用的材料门槛。") }
        };
        return rows.Select((row, i) =>
        {
            var hasMockVerification = row.Item3 is "已核验满足" or "已确认阻断";
            return new ForecastConstraintSnapshot(
                Guid.Parse($"d8000000-0000-4000-8000-{variant:0000}{i + 1:00000000}"), scenario, row.Item1, row.Item2, row.Item3, row.Item4,
                new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28), hasMockVerification ? new DateTimeOffset(2026, 10, 22, 15, 0, 0, TimeSpan.FromHours(8)) : null,
                hasMockVerification ? "Mock核验记录" : "待核验/演示", row.Item5, "ScheduleDesk显式Mock约束；不构成开工许可");
        }).ToArray();
    }
    private static IReadOnlyDictionary<ForecastMilestoneId, DateOnly?> Shift(IReadOnlyDictionary<ForecastMilestoneId, DateOnly?> source, int days) =>
        Enumerable.ToDictionary(source.AsEnumerable(), pair => pair.Key, pair => pair.Value is { } date ? date.AddDays(-days) : (DateOnly?)null);
    private static ForecastMilestoneSnapshot M(string id, string wbs, string name, DateOnly? contract,
        string control, string? f1, string? f2, string source, string confidence) => new(
        new(new Guid("b2000000-0000-4000-8000-" + id)),
        wbs switch { "1.2.3" => Task("000000000123"), "1.2.2.1" => Task("000000001221"), "1.5.2" => Task("000000000151"), "1.5.3" => null, "1.1.2" => Task("000000000112"), _ => null },
        wbs, name, contract, DateOnly.Parse(control), f1 is null ? null : DateOnly.Parse(f1), f2 is null ? null : DateOnly.Parse(f2), source, confidence);
}

public sealed class MilestoneComparisonViewModel(ForecastMilestoneSnapshot snapshot) : INotifyPropertyChanged
{
    private bool isSelected;
    private DateOnly? f2Date = snapshot.F2Date;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ForecastMilestoneId Id => snapshot.Id;
    public string MilestoneIdLabel => Id.Value.ToString("N")[24..];
    public string StableIdentityTooltip => $"MilestoneId：{Id.Value:D}\nCPM TaskId：{(TaskId is { } task ? task.Value.ToString("D") : "无关联工作项")}";
    public TaskId? TaskId => snapshot.TaskId;
    public string WbsCode => snapshot.WbsCode;
    public string Name => snapshot.Name;
    public DateOnly? ContractDate => snapshot.ContractDate;
    public DateOnly? ControlDate => snapshot.ControlDate;
    public DateOnly? F1Date => snapshot.F1Date;
    public DateOnly? F2Date => f2Date;
    public string Source => snapshot.Source;
    public string Confidence => snapshot.Confidence;
    public bool IsSelected { get => isSelected; internal set { if (isSelected == value) return; isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public string ContractLabel => Label(ContractDate);
    public string ControlLabel => Label(ControlDate);
    public string F1Label => Label(F1Date);
    public string F2Label => Label(F2Date);
    public string F1VarianceLabel => Variance(F1Date, ControlDate);
    public string F2VarianceLabel => Variance(F2Date, ControlDate);
    public string ImprovementLabel => F1Date is { } f1 && F2Date is { } f2 ? $"{f1.DayNumber - f2.DayNumber:+#;-#;0} 天（自然日）" : "无数据";
    public string F2DelayLabel => Variance(F2Date, ControlDate);
    public string IdentityHint => TaskId is { } task ? $"关联工作项 {WbsCode} · {task.Value:D}" : "无关联工作项";
    private static string Label(DateOnly? date) => date?.ToString("yyyy-MM-dd") ?? "无数据";
    private static string Variance(DateOnly? forecast, DateOnly? control) => forecast is { } f && control is { } c ? $"{f.DayNumber - c.DayNumber:+#;-#;0} 天（自然日）" : "无数据";
    internal void UpdateF2Date(DateOnly? value)
    {
        if (f2Date == value) return;
        f2Date = value;
        PropertyChanged?.Invoke(this, new(nameof(F2Date)));
        PropertyChanged?.Invoke(this, new(nameof(F2Label)));
        PropertyChanged?.Invoke(this, new(nameof(F2VarianceLabel)));
        PropertyChanged?.Invoke(this, new(nameof(F2DelayLabel)));
        PropertyChanged?.Invoke(this, new(nameof(ImprovementLabel)));
    }
}

public sealed class ForecastCandidateChoice(ForecastF2CandidateSnapshot snapshot)
{
    public ForecastF2CandidateSnapshot Snapshot { get; } = snapshot;
    public ForecastScenarioId Id => Snapshot.Id;
    public string Name => Snapshot.Name;
    public string Description => Snapshot.Description;
    public string Details => $"{Snapshot.Description}  |  假设：{string.Join("；", Snapshot.Assumptions)}  |  来源：{Snapshot.Source}  |  生成：{Snapshot.GeneratedAt:yyyy-MM-dd HH:mm zzz}  |  {Snapshot.ApprovalStatus}";
}
public sealed record ForecastScenarioComparisonRow(string Name, string Description, string CompletionDate, string Status);
public sealed class ForecastResourceLoadViewModel(ForecastResourceDemandSnapshot demand, ForecastResourceSupplySnapshot? supply)
{
    public Guid Id => demand.Id;
    public Guid ResourceId => demand.ResourceId;
    public ForecastScenarioId ScenarioId => demand.ScenarioId;
    public string ResourceName => demand.ResourceName;
    public string TradeOrArea => demand.TradeOrArea;
    public DateOnly StartDate => demand.StartDate;
    public DateOnly EndDate => demand.EndDate;
    public string DateRange => $"{StartDate:yyyy-MM-dd} 至 {EndDate:yyyy-MM-dd}";
    public decimal? Demand => demand.Quantity;
    public string Unit => demand.Unit;
    public decimal? Declared => supply?.DeclaredQuantity;
    public decimal? Locked => supply?.LockedQuantity;
    public decimal? Arrived => supply?.ArrivedQuantity;
    public decimal? Capability => supply?.SimulatedCapability;
    public decimal? Gap => Demand is { } need && Capability is { } available ? need - available : null;
    public bool IsOverCapacity => Gap is > 0;
    public bool IsCapacityUnknown => Demand is null || Capability is null;
    public string DemandLabel => Amount(Demand);
    public string CapabilityLabel => Amount(Capability);
    public string GapLabel => Gap is { } gap ? $"{gap:+#;-#;0} {Unit}" : "未核算";
    public string SupplyStatus => supply?.VerificationStatus ?? "缺少供给Mock数据";
    public string Source => $"需求：{demand.Source}；供给：{supply?.Source ?? "无数据"}";
    public string Details => $"{ResourceName} · {TradeOrArea}\n时间：{DateRange}\n需求：{DemandLabel} {Unit}\n模拟可用能力：{CapabilityLabel} {Unit}\n需求差额（正数=缺口）：{GapLabel}\n申报：{Amount(Declared)} {Unit}（{supply?.ReportingParty ?? "申报方未录入"}）；资源锁定：{Amount(Locked)} {Unit}；实际到场：{Amount(Arrived)} {Unit}\n核验：{SupplyStatus}\n{Source}";
    private static string Amount(decimal? value) => value?.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) ?? "未核算";
}
public sealed record ForecastCostComparisonRow(string Category, string ScenarioA, string ScenarioB, string ScenarioC, string Currency, string PricingBasis);
public sealed record ForecastCostTotalRow(string Name, string Total, string Status, bool IsSelected);
public sealed class ForecastConstraintViewModel(ForecastConstraintSnapshot snapshot)
{
    public Guid Id => snapshot.Id;
    public ForecastScenarioId ScenarioId => snapshot.ScenarioId;
    public string Name => snapshot.Name;
    public string Category => snapshot.Category;
    public string Status => snapshot.Status;
    public bool IsMandatory => snapshot.IsMandatory;
    public string IsMandatoryLabel => IsMandatory ? "是 · 强制前置" : "否 · 非强制";
    public DateOnly? ValidFrom => snapshot.ValidFrom;
    public DateOnly? ValidTo => snapshot.ValidTo;
    public DateTimeOffset? CheckedAt => snapshot.CheckedAt;
    public string CheckedAtLabel => CheckedAt?.ToString("yyyy-MM-dd HH:mm zzz") ?? "无核验时间";
    public string VerificationStatus => snapshot.VerificationStatus;
    public string Description => snapshot.Description;
    public string Source => snapshot.Source;
}

public sealed class ForecastDriverViewModel(ForecastDriverSnapshot driver, ForecastF2CandidateSnapshot candidate,
    IReadOnlyList<ForecastMilestoneSnapshot> milestones)
{
    public ForecastDriverId Id => driver.Id;
    public ForecastScenarioId ScenarioId => driver.ScenarioId;
    public string Name => driver.Name;
    public string Category => driver.Category;
    public string CauseDescription => driver.CauseDescription;
    public TaskId? TaskId => driver.TaskId;
    public ForecastMilestoneId? MilestoneId => driver.MilestoneId;
    public Guid? ResourceId => driver.ResourceId;
    public Guid? ConstraintId => driver.ConstraintId;
    public bool HasTask => TaskId is not null;
    public bool HasResource => ResourceId is not null;
    public bool HasConstraint => ConstraintId is not null;
    public string TaskLabel => TaskId is { } task && milestones.FirstOrDefault(item => item.TaskId == task) is { } milestone
        ? $"{milestone.WbsCode} · {milestone.Name}" : TaskId is { } id ? $"任务引用 {id.Value:D}" : "未关联工作项";
    public string MilestoneLabel => MilestoneId is { } id && milestones.FirstOrDefault(item => item.Id == id) is { } milestone
        ? $"{milestone.WbsCode} · {milestone.Name}" : MilestoneId is null ? "未关联里程碑" : "里程碑引用失效";
    public string DateComparison => driver.ImpactExplanation;
    public string ImpactDirection => driver.ImpactDirection;
    public string EvidenceConclusion => driver.EvidenceSufficientForActualImpact ? "证据足以支持实际影响判断" : "证据不足 · 实际工期影响未验证";
    public string Source => driver.Source;
    public DateTimeOffset RecordedAt => driver.RecordedAt;
    public string RecordedAtLabel => RecordedAt.ToString("yyyy-MM-dd HH:mm zzz");
    public string RecordStatusLabel => $"{RecordedAtLabel} · {VerificationStatus}";
    public string VerificationStatus => driver.VerificationStatus;
    public ForecastCorrectionMeasureSnapshot Measure => driver.Measure;
    public string MeasurePurpose => Measure.Purpose;
    public string MeasureResponsibleParty => $"责任主体（Mock）：{Measure.ResponsibleParty}；方案状态：{candidate.ApprovalStatus}";
    public string ApprovalStatus => candidate.ApprovalStatus;
    public string ResourceReferenceLabel => Measure.ResourceIds.Count == 0 ? "未关联资源" : string.Join("；", Measure.ResourceIds.Select(resourceId =>
        candidate.ResourceDemands?.FirstOrDefault(item => item.ResourceId == resourceId && item.ScenarioId == ScenarioId) is { } demand
            ? $"{demand.ResourceName} · {demand.TradeOrArea} · 需求 {Amount(demand.Quantity)} {demand.Unit}（{demand.StartDate:yyyy-MM-dd} 至 {demand.EndDate:yyyy-MM-dd}）"
            : "资源需求引用缺失或失效"));
    public string ResourceSupplyStatusLabel => Measure.ResourceIds.Count == 0 ? "供给未关联，不能推断资源已落实" : string.Join("；", Measure.ResourceIds.Select(resourceId =>
        candidate.ResourceSupplies?.FirstOrDefault(item => item.ResourceId == resourceId && item.ScenarioId == ScenarioId) is { } supply
            ? $"{supply.ResourceName}：模拟能力 {Amount(supply.SimulatedCapability)} {supply.Unit}；申报 {Amount(supply.DeclaredQuantity)}；锁定 {Amount(supply.LockedQuantity)}；实际到场 {Amount(supply.ArrivedQuantity)}（{supply.VerificationStatus}）"
            : "供给引用缺失；不能推断资源已落实"));
    public string ConstraintReferenceLabel => ConstraintId is { } constraintId && candidate.Constraints?.FirstOrDefault(item => item.Id == constraintId) is { } constraint
        ? $"{constraint.Name} · {constraint.Status} · {(constraint.IsMandatory ? "强制前置" : "非强制")} · {constraint.VerificationStatus}" : "施工条件引用缺失或失效";
    public string CostReferenceLabel => driver.Measure.CostItemIds.Count == 0 ? "未关联增量成本" : string.Join("；", driver.Measure.CostItemIds.Select(id =>
        candidate.Costs?.FirstOrDefault(item => item.Id == id) is { } cost
            ? $"{cost.Category}：{(cost.Amount is { } amount ? $"{cost.Currency} {amount:N0}" : "未核算")}" : "成本引用失效"));
    public string RequiredConditionStatus => driver.Measure.RequiredConstraintIds.Count == 0 ? "未声明必要条件引用" : string.Join("；", driver.Measure.RequiredConstraintIds.Select(id =>
        candidate.Constraints?.FirstOrDefault(item => item.Id == id) is { } condition
            ? $"{condition.Name}：{condition.Status}{(condition.IsMandatory ? "（强制）" : "")}" : "必要条件引用失效"));
    public string StableIdentityTooltip => $"DriverId：{Id.Value:D}\nScenarioId：{ScenarioId.Value:D}\nTaskId：{TaskId?.Value.ToString("D") ?? "无"}\nMilestoneId：{MilestoneId?.Value.ToString("D") ?? "无"}\nResourceId：{ResourceId?.ToString("D") ?? "无"}\nConstraintId：{ConstraintId?.ToString("D") ?? "无"}";
    private static string Amount(decimal? value) => value?.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) ?? "未核算";
}

public sealed class ForecastRiskViewModel(ForecastRiskSnapshot snapshot)
{
    public ForecastRiskScenarioId Id => snapshot.Id;
    public ForecastScenarioId ScenarioId => snapshot.ScenarioId;
    public string Name => snapshot.Name;
    public string Category => snapshot.Category;
    public string TriggerCondition => snapshot.TriggerCondition;
    public string TimeWindow => snapshot.TimeWindow;
    public TaskId? TaskId => snapshot.TaskId;
    public ForecastMilestoneId? MilestoneId => snapshot.MilestoneId;
    public ForecastDriverId? DriverId => snapshot.DriverId;
    public Guid? ConstraintId => snapshot.ConstraintId;
    public Guid? ResourceId => snapshot.ResourceId;
    public string Status => snapshot.Status;
    public string VerificationStatus => snapshot.VerificationStatus;
    public string StatusVerificationLabel => $"{Status} · {VerificationStatus}";
    public string ResponsibleParty => snapshot.ResponsibleParty;
    public string Response => snapshot.Response;
    public int? AssumedImpactDays => snapshot.AssumedImpactDays;
    public string ImpactLabel => snapshot.AssumedImpactDays is { } days
        ? $"模拟假设影响：{days}自然日（非CPM独立贡献）" : "未提供模拟影响天数";
    public string AssociationLabel => $"{(TaskId is { } task ? $"Task {task.Value.ToString("N")[24..]}" : "无Task")}; {(MilestoneId is { } milestone ? $"节点 {milestone.Value.ToString("N")[24..]}" : "无节点")}";
    public string ImpactBasis => snapshot.ImpactBasis;
    public string Source => snapshot.Source;
    public string StableIdentityTooltip => $"RiskScenarioId：{Id.Value:D}\nScenarioId：{ScenarioId.Value:D}\nTaskId：{TaskId?.Value.ToString("D") ?? "无"}\nMilestoneId：{MilestoneId?.Value.ToString("D") ?? "无"}";
}

public sealed class ForecastViewModel : INotifyPropertyChanged
{
    private MilestoneComparisonViewModel? selectedMilestone;
    private double pixelsPerDay = 2.4;
    private double timelineViewportWidth = 1200;
    private ForecastCandidateChoice? selectedCandidate;
    private ForecastResourceLoadViewModel? selectedResource;
    private ForecastRiskViewModel? selectedRisk;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ForecastScenarioSnapshot Snapshot { get; }
    public ObservableCollection<MilestoneComparisonViewModel> Milestones { get; }
    public ObservableCollection<ForecastCandidateChoice> Candidates { get; }
    public ObservableCollection<ForecastScenarioComparisonRow> CandidateComparison { get; } = [];
    public ObservableCollection<ForecastResourceLoadViewModel> ResourceLoads { get; } = [];
    public ObservableCollection<ForecastCostComparisonRow> CostComparison { get; } = [];
    public ObservableCollection<ForecastCostTotalRow> CostTotals { get; } = [];
    public ObservableCollection<ForecastConstraintViewModel> SelectedConstraints { get; } = [];
    public ObservableCollection<ForecastDriverViewModel> SelectedDrivers { get; } = [];
    public ObservableCollection<ForecastRiskViewModel> SelectedRisks { get; } = [];
    public ForecastResourceLoadViewModel? SelectedResource { get => selectedResource; set { if (selectedResource == value) return; selectedResource = value; Notify(); Notify(nameof(SelectedResourceDetails)); } }
    public ForecastCandidateChoice? SelectedCandidate { get => selectedCandidate; set { if (value is null || selectedCandidate?.Id == value.Id) return; if (!SelectScenario(value.Id)) return; } }
    public DateOnly DataDate => Snapshot.DataDate;
    public string V0Label => Snapshot.V0Label;
    public string ApprovedVersionLabel => Snapshot.ApprovedVersionLabel ?? "无已明确批准的Vn版本";
    public string ControlPlanLabel => Snapshot.ControlPlanLabel;
    public string F1Label => Snapshot.F1Label;
    public string F1SnapshotDateLabel => Snapshot.F1SnapshotDate.ToString("yyyy-MM-dd");
    public string F2Label => SelectedCandidate?.Name ?? Snapshot.F2Label;
    public string F2SnapshotDateLabel => Snapshot.F2SnapshotDate.ToString("yyyy-MM-dd");
    public string F1GenerationStatus => Snapshot.F1GenerationStatus;
    public string F2GenerationStatus => Snapshot.F2GenerationStatus;
    public string SelectedCandidateDetails => SelectedCandidate?.Details ?? "無可用候選情景";
    public string SelectedResourceDetails => SelectedResource?.Details ?? "选择资源负荷行查看时间区间、供需口径及数据来源。";
    public ForecastRiskViewModel? SelectedRisk { get => selectedRisk; set { if (selectedRisk == value) return; selectedRisk = value; Notify(); Notify(nameof(SelectedRiskDetails)); } }
    public string SelectedRiskDetails => SelectedRisk is null ? "选择风险查看触发条件、关联工作项、措施及来源。" : $"{SelectedRisk.TriggerCondition}；时间窗：{SelectedRisk.TimeWindow}。状态：{SelectedRisk.Status} / {SelectedRisk.VerificationStatus}。责任：{SelectedRisk.ResponsibleParty}。应对：{SelectedRisk.Response}。{SelectedRisk.ImpactLabel}；{SelectedRisk.ImpactBasis}。来源：{SelectedRisk.Source}";
    public string SelectedScenarioCostStatus => SelectedCandidate is null ? "未核算" : CostTotal(SelectedCandidate.Snapshot.Costs);
    public string SelectedScenarioConstraintSummary => ConstraintReadiness(SelectedCandidate?.Snapshot.Constraints, SelectedCandidate?.Snapshot.ResourceDemands, SelectedCandidate?.Snapshot.ResourceSupplies);
    public string SelectedImplementationConditionLabel => SelectedCandidate?.Snapshot.Constraints?.Any(item => item.IsMandatory && item.Status == "已确认阻断") == true
        ? "实施条件存在强制阻断" : SelectedScenarioConstraintSummary;
    public string AnalysisBoundary => "只读Mock分析 · 非资源平衡试算 · 未验证可实施 · 不构成批准或开工许可";
    public string NaturalDayNote => "偏差为日期间自然日差；不代表CPM日历工期影响。";
    public string UncertaintyRangeLabel => SelectedCandidate?.Snapshot.Uncertainty is { OptimisticDate: not null, BaseDate: not null, PessimisticDate: not null } uncertainty
        ? $"人工预设日期范围：乐观 {uncertainty.OptimisticDate:yyyy-MM-dd} / 基准 {uncertainty.BaseDate:yyyy-MM-dd} / 悲观 {uncertainty.PessimisticDate:yyyy-MM-dd}"
        : "预测范围未评估";
    public string UncertaintyStatusLabel => SelectedCandidate?.Snapshot.Uncertainty is { } uncertainty
        ? $"数据完整性：{uncertainty.DataCompleteness}；模型/计算：{uncertainty.CalculationStatus}；来源核验：{uncertainty.SourceVerificationStatus}；可信度：{uncertainty.ConfidenceStatus}。候选F2之间的日期差不构成概率区间。"
        : "不确定性评估数据未提供；预测范围未评估。";
    public string DecisionCompletionDate => CompletionDate(SelectedCandidate?.Snapshot);
    public string DecisionImprovement => CompletionDifference(SelectedCandidate?.Snapshot, true);
    public string DecisionControlVariance => CompletionDifference(SelectedCandidate?.Snapshot, false);
    public string DecisionResourceGaps => ResourceGaps(SelectedCandidate?.Snapshot);
    public string DecisionCostSummary => CostDecision(SelectedCandidate?.Snapshot);
    public string DecisionBlockers => DecisionBlockerLabel(SelectedCandidate?.Snapshot);
    public string DecisionWorkfaceRisks => SelectedCandidate?.Snapshot.Constraints?.Where(item => item.Category.Contains("工作面", StringComparison.Ordinal) || item.Category.Contains("交叉", StringComparison.Ordinal) || item.Status == "存在风险或资源冲突").Select(item => $"{item.Name}：{item.Status}").DefaultIfEmpty("无明确工作面记录；仍需核验").Aggregate((a,b)=>$"{a}；{b}") ?? "施工约束无数据";
    public string DecisionAssumptions => SelectedCandidate is null ? "未选择F2情景" : string.Join("；", SelectedCandidate.Snapshot.Assumptions);
    public string DecisionActions => BuildDecisionActions(SelectedCandidate?.Snapshot);
    public string ProtectionSummary => GetProtectionSummary(SelectedCandidate?.Snapshot);
    public double PixelsPerDay { get => pixelsPerDay; set { var next = Math.Clamp(value, .8, 8); if (Math.Abs(next - pixelsPerDay) < .01) return; pixelsPerDay = next; Notify(); Notify(nameof(TimelineWidth)); } }
    public double TimelineWidth => Math.Clamp(Math.Max(timelineViewportWidth, 194 + (LatestDay.DayNumber - EarliestDay.DayNumber + 28) * PixelsPerDay), 800, 5000);
    public DateOnly EarliestDay => Milestones.SelectMany(Dates).Min();
    public DateOnly LatestDay => Milestones.SelectMany(Dates).Max();
    public MilestoneComparisonViewModel? SelectedMilestone { get => selectedMilestone; set { if (selectedMilestone == value) return; if (selectedMilestone is not null) selectedMilestone.IsSelected = false; selectedMilestone = value; if (selectedMilestone is not null) selectedMilestone.IsSelected = true; Notify(); Notify(nameof(SelectedSummary)); Notify(nameof(SelectedSource)); Notify(nameof(SelectedConfidence)); } }
    public string SelectedSummary => SelectedMilestone is null ? "请选择里程碑" : $"{SelectedMilestone.WbsCode} · {SelectedMilestone.Name}  |  控制 {SelectedMilestone.ControlLabel}  |  F1 {SelectedMilestone.F1Label}  |  F2 {SelectedMilestone.F2Label}  |  F1相对控制（正数=延期）{SelectedMilestone.F1VarianceLabel}  |  F2相对控制（正数=延期）{SelectedMilestone.F2VarianceLabel}  |  F2相对F1（正数=追回）{SelectedMilestone.ImprovementLabel}";
    public string SelectedSource => SelectedMilestone?.Source ?? "选择节点后查看来源";
    public string SelectedConfidence => SelectedMilestone?.Confidence ?? "无数据";
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand FitRangeCommand { get; }
    public ForecastViewModel(IForecastScenarioReader reader, ProjectContext project)
    {
        Snapshot = reader.Read(project); Milestones = new(Snapshot.Milestones.Select(item => new MilestoneComparisonViewModel(item)));
        Candidates = new((Snapshot.F2Candidates ?? []).Select(c => new ForecastCandidateChoice(c)));
        selectedCandidate = Candidates.FirstOrDefault();
        ApplyCandidate(selectedCandidate);
        SelectedMilestone = Milestones.FirstOrDefault();
        ZoomInCommand = new RelayCommand(_ => PixelsPerDay *= 1.25);
        ZoomOutCommand = new RelayCommand(_ => PixelsPerDay /= 1.25);
        FitRangeCommand = new RelayCommand(_ => FitTimelineRange(timelineViewportWidth));
    }
    public bool SelectScenario(ForecastScenarioId id)
    {
        var choice = Candidates.FirstOrDefault(candidate => candidate.Id == id);
        if (choice is null) return false;
        if (selectedCandidate?.Id == choice.Id) return true;
        selectedCandidate = choice;
        ApplyCandidate(choice);
        Notify(nameof(SelectedCandidate)); Notify(nameof(F2Label)); Notify(nameof(SelectedCandidateDetails));
        Notify(nameof(SelectedSummary)); Notify(nameof(SelectedSource)); Notify(nameof(SelectedConfidence));
        Notify(nameof(SelectedScenarioCostStatus)); Notify(nameof(SelectedScenarioConstraintSummary));
        Notify(nameof(SelectedImplementationConditionLabel));
        NotifyDecisionProperties();
        Notify(nameof(EarliestDay)); Notify(nameof(LatestDay)); Notify(nameof(TimelineWidth));
        return true;
    }
    public bool SelectScenario(Guid id) => SelectScenario(new ForecastScenarioId(id));
    private void ApplyCandidate(ForecastCandidateChoice? choice)
    {
        if (choice is null) return;
        foreach (var milestone in Milestones)
            milestone.UpdateF2Date(choice.Snapshot.MilestoneDates.TryGetValue(milestone.Id, out var date) ? date : null);
        CandidateComparison.Clear();
        foreach (var candidate in Candidates)
        {
            var completion = Snapshot.Milestones.FirstOrDefault(m => m.Name == "竣工交付");
            var date = completion is not null && candidate.Snapshot.MilestoneDates.TryGetValue(completion.Id, out var value) ? value : null;
            CandidateComparison.Add(new(candidate.Name, candidate.Description, date?.ToString("yyyy-MM-dd") ?? "无数据", candidate.Snapshot.ApprovalStatus));
        }
        var previousResourceId = SelectedResource?.ResourceId;
        ResourceLoads.Clear();
        foreach (var demand in choice.Snapshot.ResourceDemands ?? [])
        {
            var supply = (choice.Snapshot.ResourceSupplies ?? []).FirstOrDefault(item =>
                item.ResourceId == demand.ResourceId && item.StartDate == demand.StartDate &&
                item.EndDate == demand.EndDate && item.ScenarioId == choice.Id);
            ResourceLoads.Add(new(demand, supply));
        }
        SelectedResource = ResourceLoads.FirstOrDefault(row => row.ResourceId == previousResourceId) ?? ResourceLoads.FirstOrDefault();
        SelectedConstraints.Clear();
        foreach (var constraint in choice.Snapshot.Constraints ?? []) SelectedConstraints.Add(new(constraint));
        SelectedDrivers.Clear();
        foreach (var driver in choice.Snapshot.Drivers ?? [])
            if (driver.ScenarioId == choice.Id) SelectedDrivers.Add(new(driver, choice.Snapshot, Snapshot.Milestones));
        SelectedRisks.Clear();
        foreach (var risk in choice.Snapshot.Risks ?? [])
            if (risk.ScenarioId == choice.Id) SelectedRisks.Add(new(risk));
        SelectedRisk = SelectedRisks.FirstOrDefault();
        BuildCostComparisons();
        NotifyDecisionProperties();
    }
    private void NotifyDecisionProperties()
    {
        foreach (var property in new[] { nameof(UncertaintyRangeLabel), nameof(UncertaintyStatusLabel), nameof(DecisionCompletionDate), nameof(DecisionImprovement), nameof(DecisionControlVariance), nameof(DecisionResourceGaps), nameof(DecisionCostSummary), nameof(DecisionBlockers), nameof(DecisionWorkfaceRisks), nameof(DecisionAssumptions), nameof(DecisionActions), nameof(ProtectionSummary) }) Notify(property);
    }
    private string CompletionDate(ForecastF2CandidateSnapshot? candidate)
    {
        var completion = Snapshot.Milestones.FirstOrDefault(m => m.Name == "竣工交付");
        return completion is not null && candidate is not null && candidate.MilestoneDates.TryGetValue(completion.Id, out var date)
            ? date?.ToString("yyyy-MM-dd") ?? "无数据" : "无数据";
    }
    private string CompletionDifference(ForecastF2CandidateSnapshot? candidate, bool improvement)
    {
        var completion = Snapshot.Milestones.FirstOrDefault(m => m.Name == "竣工交付");
        if (completion is null || candidate is null || completion.F1Date is not { } f1 || !candidate.MilestoneDates.TryGetValue(completion.Id, out var f2) || f2 is null) return "无数据";
        var delta = improvement ? f1.DayNumber - f2.Value.DayNumber : completion.ControlDate is { } control ? f2.Value.DayNumber - control.DayNumber : (int?)null;
        if (delta is not { } days) return "无控制计划日期";
        if (improvement) return days > 0 ? $"追回 +{days} 自然日" : days < 0 ? $"晚于F1 {Math.Abs(days)} 自然日" : "与F1相同 · 0自然日";
        return days > 0 ? $"延期 +{days} 自然日" : days < 0 ? $"提前 {Math.Abs(days)} 自然日" : "符合控制节点 · 0自然日";
    }
    private static string ResourceGaps(ForecastF2CandidateSnapshot? candidate)
    {
        if (candidate?.ResourceDemands is not { Count: > 0 } demands || candidate.ResourceSupplies is null) return "资源供需数据未核算";
        var gaps = demands.Select(demand =>
        {
            var supply = candidate.ResourceSupplies.FirstOrDefault(item => item.ResourceId == demand.ResourceId && item.StartDate == demand.StartDate && item.EndDate == demand.EndDate);
            return (demand, gap: demand.Quantity is { } need && supply?.SimulatedCapability is { } capacity ? need - capacity : (decimal?)null);
        }).Where(row => row.gap is > 0 || row.gap is null).Select(row => row.gap is { } value
            ? $"{row.demand.ResourceName}缺口 {value:N0} {row.demand.Unit}（{row.demand.StartDate:MM-dd}至{row.demand.EndDate:MM-dd}）"
            : $"{row.demand.ResourceName}能力未核算").ToArray();
        return gaps.Length == 0 ? "未见模拟能力缺口（不代表已落实资源）" : string.Join("；", gaps);
    }
    private static string CostDecision(ForecastF2CandidateSnapshot? candidate)
    {
        var costs = candidate?.Costs;
        if (costs is null || costs.Count == 0) return "模拟增量成本未核算";
        var total = costs.Where(item => item.Amount is not null).Sum(item => item.Amount!.Value);
        var missing = costs.Count(item => item.Amount is null);
        return missing == 0 ? $"Mock增量 ¥{total:N0} CNY；未核验估算" : $"已录入 ¥{total:N0} CNY；另有 {missing} 项未核算，缺失不视为零";
    }
    private static string DecisionBlockerLabel(ForecastF2CandidateSnapshot? candidate)
    {
        if (candidate?.Constraints is null) return "施工条件无数据；实施条件未核验";
        if (candidate.Constraints.Any(item => item.IsMandatory && item.Status == "已确认阻断")) return "存在强制安全/质量/许可阻断；方案尚不具备已核验实施条件";
        if (candidate.Constraints.Any(item => item.IsMandatory && item.Status != "已核验满足" && item.Status != "不适用")) return "强制前置条件尚未全部核验；不得标记已具备实施条件";
        return "未发现已确认强制阻断；实施条件仍未核验批准";
    }
    private static string BuildDecisionActions(ForecastF2CandidateSnapshot? candidate)
    {
        if (candidate is null) return "未选择F2情景";
        var actions = new List<string>();
        if (candidate.Constraints?.Any(item => item.IsMandatory && item.Status == "已确认阻断") == true) actions.Add("管理层协调并核实强制许可/安全阻断解除条件");
        if (candidate.ResourceDemands?.Any(demand => demand.Quantity is { } need && candidate.ResourceSupplies?.FirstOrDefault(item => item.ResourceId == demand.ResourceId && item.StartDate == demand.StartDate && item.EndDate == demand.EndDate)?.SimulatedCapability is { } cap && need > cap) == true) actions.Add("核实模拟资源缺口及班组落实情况");
        if (candidate.Costs?.Any(item => item.Amount is null) == true) actions.Add("补充未核算的模拟成本项目");
        if (candidate.Assumptions.Count > 0 || candidate.Drivers?.Any(item => !item.EvidenceSufficientForActualImpact) == true) actions.Add("确认未验证假设与风险来源");
        return actions.Count == 0 ? "无明确Mock协调事项；仍需人工审核方案及实施条件" : string.Join("；", actions);
    }
    private string GetProtectionSummary(ForecastF2CandidateSnapshot? candidate)
    {
        if (candidate is null) return "无方案数据";
        var completion = Snapshot.Milestones.FirstOrDefault(m => m.Name == "竣工交付");
        var item = completion is null ? null : candidate.Protections?.FirstOrDefault(p => p.MilestoneId == completion.Id && p.ScenarioId == candidate.Id);
        if (item is null) return "合同节点/控制计划/内部目标：无完整保护记录；管理时间储备：未配置；剩余保护空间：未评估";
        string DateLabel(DateOnly? value) => value?.ToString("yyyy-MM-dd") ?? "无数据";
        return $"合同节点 {DateLabel(item.ContractDate)}；控制计划节点 {DateLabel(item.ControlDate)}；内部提前目标 {DateLabel(item.InternalTargetDate)}；已分配管理时间储备 {(item.AllocatedManagementReserveDays is { } days ? $"{days}自然日" : "未配置")}；预测偏差/剩余保护空间未评估。{item.ReserveSource}。{item.VerificationStatus}";
    }
    public bool SelectDriverResource(ForecastDriverViewModel driver)
    {
        if (SelectedCandidate?.Id != driver.ScenarioId || driver.ResourceId is not { } id) return false;
        var row = ResourceLoads.FirstOrDefault(item => item.ResourceId == id && item.ScenarioId == driver.ScenarioId);
        if (row is null) return false;
        SelectedResource = row;
        return true;
    }
    public bool SelectDriverConstraint(ForecastDriverViewModel driver)
    {
        if (SelectedCandidate?.Id != driver.ScenarioId || driver.ConstraintId is not { } id) return false;
        return SelectedConstraints.Any(item => item.Id == id && item.ScenarioId == driver.ScenarioId);
    }
    public bool SelectRiskDriver(ForecastRiskViewModel risk)
    {
        if (SelectedCandidate?.Id != risk.ScenarioId || !SelectedRisks.Any(item => item.Id == risk.Id) || risk.DriverId is not { } id) return false;
        var driver = SelectedDrivers.FirstOrDefault(item => item.Id == id && item.ScenarioId == risk.ScenarioId);
        if (driver is null) return false;
        return true;
    }
    public bool SelectRiskConstraint(ForecastRiskViewModel risk)
    {
        return SelectedCandidate?.Id == risk.ScenarioId && SelectedRisks.Any(item => item.Id == risk.Id) && risk.ConstraintId is { } id && SelectedConstraints.Any(item => item.Id == id && item.ScenarioId == risk.ScenarioId);
    }
    private void BuildCostComparisons()
    {
        CostComparison.Clear(); CostTotals.Clear();
        var scenarioCosts = Candidates.Select(c => c.Snapshot.Costs ?? []).ToArray();
        var categories = scenarioCosts.SelectMany(items => items).Select(item => item.Category).Distinct().ToArray();
        foreach (var category in categories)
        {
            string Get(IReadOnlyList<ForecastCostItemSnapshot> items) =>
                items.FirstOrDefault(item => item.Category == category) is { } item ? CostAmount(item.Amount) : "未核算";
            var first = scenarioCosts.SelectMany(items => items).First(item => item.Category == category);
            CostComparison.Add(new(category, Get(scenarioCosts.ElementAtOrDefault(0) ?? []),
                Get(scenarioCosts.ElementAtOrDefault(1) ?? []), Get(scenarioCosts.ElementAtOrDefault(2) ?? []),
                first.Currency, first.PricingBasis));
        }
        foreach (var candidate in Candidates)
        {
            var costs = candidate.Snapshot.Costs;
            CostTotals.Add(new(candidate.Name, CostTotal(costs),
                costs is null ? "未核算" : costs.Any(item => item.Amount is null) ? "部分项目未核算" : "Mock估算；未核验",
                candidate.Id == SelectedCandidate?.Id));
        }
    }
    private static string CostTotal(IReadOnlyList<ForecastCostItemSnapshot>? costs) =>
        costs is null || costs.Count == 0 || costs.Any(item => item.Amount is null)
            ? "未核算" : $"¥{costs.Sum(item => item.Amount!.Value).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} CNY";
    private static string CostAmount(decimal? amount) => amount is { } value
        ? $"¥{value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}" : "未核算";
    private static string ConstraintReadiness(IReadOnlyList<ForecastConstraintSnapshot>? constraints,
        IReadOnlyList<ForecastResourceDemandSnapshot>? demands, IReadOnlyList<ForecastResourceSupplySnapshot>? supplies)
    {
        if (constraints is null || constraints.Count == 0) return "施工条件未核算；不能判断具备实施条件";
        if (constraints.Any(item => item.IsMandatory && item.Status == "已确认阻断")) return "存在强制条件阻断 · 不能标记具备实施条件";
        if (constraints.Any(item => item.IsMandatory && item.Status != "已核验满足" && item.Status != "不适用")) return "强制条件尚未充分核验 · 不能标记具备实施条件";
        if (demands is null || supplies is null || demands.Any(demand => !supplies.Any(supply =>
            supply.ResourceId == demand.ResourceId && supply.StartDate == demand.StartDate &&
            supply.EndDate == demand.EndDate && supply.SimulatedCapability is not null)))
            return "存在资源能力未核算项 · 未验证可实施";
        if (demands.Any(demand => supplies.First(supply => supply.ResourceId == demand.ResourceId &&
            supply.StartDate == demand.StartDate && supply.EndDate == demand.EndDate).SimulatedCapability < demand.Quantity))
            return "存在Mock资源需求缺口 · 未验证可实施";
        if (constraints.Any(item => item.Status == "存在风险或资源冲突")) return "存在待核验施工/资源冲突 · 未验证可实施";
        return "Mock条件均显示满足 · 未验证可实施";
    }
    public void FitTimelineRange(double viewportWidth)
    {
        if (viewportWidth > 200) timelineViewportWidth = viewportWidth;
        PixelsPerDay = Math.Clamp((timelineViewportWidth - 194) / Math.Max(1, LatestDay.DayNumber - EarliestDay.DayNumber + 28), .8, 8);
        Notify(nameof(TimelineWidth));
    }
    public void SetTimelineViewport(double viewportWidth)
    {
        if (viewportWidth <= 200 || Math.Abs(timelineViewportWidth - viewportWidth) < 2) return;
        timelineViewportWidth = viewportWidth; Notify(nameof(TimelineWidth));
    }
    private static IEnumerable<DateOnly> Dates(MilestoneComparisonViewModel m) { if (m.ContractDate is { } c) yield return c; if (m.ControlDate is { } p) yield return p; if (m.F1Date is { } f1) yield return f1; if (m.F2Date is { } f2) yield return f2; }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
