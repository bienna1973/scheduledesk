using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public readonly record struct RollingTaskId(Guid Value);

public enum RollingExecutionStatus { Planned, Ready, InProgress, Blocked }
public enum RollingRiskLevel { None, Attention, High }

/// <summary>Separate rolling-work item; its week/day offsets are independent of CPM planned dates.</summary>
public sealed record RollingPlanTask(
    RollingTaskId Id,
    int WeekNumber,
    int StartDayOffset,
    int FinishDayOffset,
    string Name,
    string Discipline,
    string Area,
    string ResponsibleParty,
    RollingExecutionStatus Status,
    RollingRiskLevel Risk,
    string ConditionSummary,
    TaskId? RelatedScheduleTaskId);

public interface IRollingPlanReader
{
    IReadOnlyList<RollingPlanTask> ReadTasks(Guid projectId);
}

/// <summary>Deterministic presentation-only fixture. Related CPM IDs are resolved explicitly by WBS code.</summary>
public sealed class MockRollingPlanReader : IRollingPlanReader
{
    private static readonly IReadOnlyList<RollingPlanTask> Tasks = CreateTasks();

    public IReadOnlyList<RollingPlanTask> ReadTasks(Guid projectId) => Tasks;

    private static IReadOnlyList<RollingPlanTask> CreateTasks()
    {
        var scheduleByWbs = new MockScheduleReader().ReadTasks(Guid.Empty).ToDictionary(task => task.WbsCode);
        TaskId Link(string wbsCode) => scheduleByWbs[wbsCode].Id;
        RollingTaskId Id(int value) => new(Guid.Parse($"c4000000-0000-4000-8000-{value:X12}"));

        return Array.AsReadOnly(new[]
        {
            new RollingPlanTask(Id(1), 1, 0, 2, "钢柱与支撑安装", "钢结构", "A区 · 轴线A–D", "钢结构班组", RollingExecutionStatus.InProgress, RollingRiskLevel.Attention, "吊装作业面与构件到场顺序需班前复核。", Link("1.2.2.1")),
            new RollingPlanTask(Id(2), 1, 1, 3, "桥架支吊架安装", "机电安装", "B区 · 1层", "机电班组", RollingExecutionStatus.Ready, RollingRiskLevel.None, "作业面已移交；按分区核对综合管线标高。", Link("1.3.1")),
            new RollingPlanTask(Id(3), 1, 2, 2, "承台混凝土养护检查", "土建工程", "基础区 · C轴", "质量管理组", RollingExecutionStatus.Planned, RollingRiskLevel.Attention, "检查记录待现场演示填写；不代表已完成验收。", Link("1.2.1")),
            new RollingPlanTask(Id(4), 2, 0, 1, "屋面板施工前材料复核", "围护工程", "屋面 · Ⅰ区", "围护施工班组", RollingExecutionStatus.Blocked, RollingRiskLevel.High, "材料批次复验资料待核对，作为Mock准备条件展示。", Link("1.4.1")),
            new RollingPlanTask(Id(5), 2, 1, 3, "低压干线路径复核", "机电安装", "A/B区 · 1层", "电气专业组", RollingExecutionStatus.Ready, RollingRiskLevel.Attention, "需协调桥架交叉位置及设备接口。", Link("1.3.1")),
            new RollingPlanTask(Id(6), 2, 3, 4, "楼承板浇筑条件核查", "主体结构", "2层 · 东侧施工段", "土建施工员", RollingExecutionStatus.Planned, RollingRiskLevel.None, "浇筑前检查模板、钢筋和预留预埋条件。", Link("1.2.2.2")),
            new RollingPlanTask(Id(7), 3, 0, 1, "消防主干管作业面移交", "消防工程", "B区 · 2层", "消防施工班组", RollingExecutionStatus.Planned, RollingRiskLevel.Attention, "关注吊顶内交叉作业与作业面交接安排。", Link("1.3.1")),
            new RollingPlanTask(Id(8), 3, 2, 2, "屋面围护进场窗口协调", "围护工程", "屋面 · Ⅱ区", "项目协调组", RollingExecutionStatus.Ready, RollingRiskLevel.High, "吊装通道及材料到场窗口需提前确认。", Link("1.4.1")),
            new RollingPlanTask(Id(9), 3, 4, 5, "联合调试准备条件确认", "系统调试", "设备区", "调试协调组", RollingExecutionStatus.Planned, RollingRiskLevel.None, "本卡为准备检查演示，不代表已完成调试或正式CPM工作。", Link("1.5.1")),
            new RollingPlanTask(Id(10), 3, 3, 4, "材料堆场与吊装通道协调", "现场协调", "北侧临设区", "施工协调组", RollingExecutionStatus.Blocked, RollingRiskLevel.Attention, "现场执行演示项未关联主计划工作项；不能依据名称推断关系。", null)
        });
    }
}
