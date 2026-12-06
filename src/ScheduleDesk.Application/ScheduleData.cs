using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public sealed record ScheduleTask(
    TaskId Id, TaskId? ParentId, string WbsCode, string Name, double PlannedDurationDays,
    DateOnly PlannedStart, DateOnly PlannedFinish, double PercentComplete,
    ScheduleTaskStatus Status, ScheduleTaskKind Kind, string Description);

public enum ScheduleRelationKind { FinishToStart, StartToStart, FinishToFinish, StartToFinish }
public enum ScheduleRelationScope { CpmLogic, FieldCoordination }
public sealed record ScheduleRelation(TaskId PredecessorId, TaskId SuccessorId, ScheduleRelationKind Kind, double LagDays,
    ScheduleRelationScope Scope = ScheduleRelationScope.CpmLogic)
{
    public string TypeLabel => Kind switch { ScheduleRelationKind.FinishToStart => "FS", ScheduleRelationKind.StartToStart => "SS", ScheduleRelationKind.FinishToFinish => "FF", _ => "SF" };
    public string LagLabel => LagDays.ToString("+0.##;-0.##;0", System.Globalization.CultureInfo.InvariantCulture) + "d";
}
public interface IScheduleReader { IReadOnlyList<ScheduleTask> ReadTasks(Guid projectId); }
public interface IScheduleRelationshipReader
{
    IReadOnlyList<ScheduleRelation> ReadRelations(Guid projectId);
    IReadOnlyList<ScheduleRelation> ReadDirectRelations(TaskId taskId);
}
public sealed record FieldProgressDraft(TaskId TaskId, DateOnly? ActualStart, DateOnly? ActualFinish, double? PercentComplete, double? RemainingDurationDays, string Note);
public interface IFieldProgressDraftReader { FieldProgressDraft? ReadDraft(TaskId taskId); }

public sealed class MockScheduleReader : IScheduleReader, IScheduleRelationshipReader
{
    private static readonly IReadOnlyList<ScheduleTask> Tasks = CreateTasks();
    private static readonly IReadOnlyList<ScheduleRelation> Relations = CreateRelations();
    public IReadOnlyList<ScheduleTask> ReadTasks(Guid projectId) => Tasks;
    public IReadOnlyList<ScheduleRelation> ReadRelations(Guid projectId) => Relations;
    public IReadOnlyList<ScheduleRelation> ReadDirectRelations(TaskId taskId) =>
        Relations.Where(relation => relation.PredecessorId == taskId || relation.SuccessorId == taskId).ToArray();

    private static IReadOnlyList<ScheduleRelation> CreateRelations()
    {
        // Read-only display examples reference the very same task identities; dates are never recomputed.
        var tasks = Tasks.ToDictionary(task => task.WbsCode);
        var relations = new List<ScheduleRelation>();
        void Add(string predecessor, string successor, ScheduleRelationKind kind, double lag = 0) =>
            relations.Add(new(tasks[predecessor].Id, tasks[successor].Id, kind, lag));
        Add("1.1.1", "1.1.2", ScheduleRelationKind.FinishToStart);
        Add("1.1.2", "1.2.1", ScheduleRelationKind.FinishToStart);
        Add("1.2.1", "1.2.2.1", ScheduleRelationKind.FinishToStart);
        Add("1.2.2.1", "1.2.2.2", ScheduleRelationKind.FinishToStart);
        Add("1.2.2.1", "1.3.1", ScheduleRelationKind.StartToStart, 3);
        Add("1.2.2.1", "1.4.1", ScheduleRelationKind.StartToStart, 25);
        Add("1.2.2.2", "1.2.3", ScheduleRelationKind.FinishToFinish);
        Add("1.2.2.2", "1.4.1", ScheduleRelationKind.FinishToFinish, -2);
        Add("1.4.1", "1.3.1", ScheduleRelationKind.StartToFinish, 19);
        Add("1.3.1", "1.3.2", ScheduleRelationKind.FinishToStart);
        Add("1.4.1", "1.4.2", ScheduleRelationKind.FinishToStart);
        Add("1.3.2", "1.5.1", ScheduleRelationKind.FinishToStart, 30);
        Add("1.5.1", "1.5.2", ScheduleRelationKind.FinishToStart);
        return relations.AsReadOnly();
    }

    private static IReadOnlyList<ScheduleTask> CreateTasks()
    {
        var rows = new List<ScheduleTask>();
        void Add(string code, string name, string id, string? parent, double duration, string start, string finish, double complete, ScheduleTaskStatus status, ScheduleTaskKind kind, string description) =>
            rows.Add(new(new TaskId(Guid.Parse(id)), parent is null ? null : new TaskId(Guid.Parse(parent)), code, name, duration, DateOnly.Parse(start), DateOnly.Parse(finish), complete, status, kind, description));

        Add("1", "智能制造厂房工程", "a1000000-0000-4000-8000-000000000001", null, 254, "2026-10-19", "2027-06-30", 68.5, ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "Mock项目级WBS汇总；工期和完成率仅用于展示。");
        Add("1.1", "设计与报批", "a1000000-0000-4000-8000-000000000011", "a1000000-0000-4000-8000-000000000001", 42, "2026-10-19", "2026-11-29", 100, ScheduleTaskStatus.Complete, ScheduleTaskKind.Summary, "设计与报批工作分组。");
        Add("1.1.1", "施工图深化", "a1000000-0000-4000-8000-000000000111", "a1000000-0000-4000-8000-000000000011", 28, "2026-10-19", "2026-11-15", 100, ScheduleTaskStatus.Complete, ScheduleTaskKind.CpmActivity, "完成建筑、结构及机电施工图深化。");
        Add("1.1.2", "专项报审与确认", "a1000000-0000-4000-8000-000000000112", "a1000000-0000-4000-8000-000000000011", 14, "2026-11-16", "2026-11-29", 100, ScheduleTaskStatus.Complete, ScheduleTaskKind.CpmActivity, "完成专项方案报审及意见闭合。");
        Add("1.2", "土建工程", "a1000000-0000-4000-8000-000000000012", "a1000000-0000-4000-8000-000000000001", 112, "2026-11-30", "2027-03-21", 82, ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "土建施工工作分组。");
        Add("1.2.1", "基础与承台", "a1000000-0000-4000-8000-000000000121", "a1000000-0000-4000-8000-000000000012", 38, "2026-11-30", "2027-01-06", 100, ScheduleTaskStatus.Complete, ScheduleTaskKind.CpmActivity, "完成基础开挖、垫层、钢筋及混凝土施工。");
        Add("1.2.2", "主体结构施工", "a1000000-0000-4000-8000-000000000122", "a1000000-0000-4000-8000-000000000012", 74, "2027-01-07", "2027-03-21", 73, ScheduleTaskStatus.AtRisk, ScheduleTaskKind.CpmActivity, "Mock CPM活动；现场产值及预测均未连接。");
        Add("1.2.2.1", "钢结构安装", "a1000000-0000-4000-8000-000000001221", "a1000000-0000-4000-8000-000000000122", 39, "2027-01-07", "2027-02-14", 88, ScheduleTaskStatus.InProgress, ScheduleTaskKind.CpmActivity, "钢柱、钢梁及支撑安装工作项。");
        Add("1.2.2.2", "楼承板与混凝土", "a1000000-0000-4000-8000-000000001222", "a1000000-0000-4000-8000-000000000122", 35, "2027-02-15", "2027-03-21", 55, ScheduleTaskStatus.AtRisk, ScheduleTaskKind.CpmActivity, "楼承板铺设及楼层混凝土施工。");
        Add("1.2.3", "主体结构验收节点", "a1000000-0000-4000-8000-000000000123", "a1000000-0000-4000-8000-000000000012", 0, "2027-03-21", "2027-03-21", 0, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.Milestone, "显式类型的Mock里程碑，仅用于甘特标记展示。");
        Add("1.2.X", "结构验收控制点", "a1000000-0000-4000-8000-00000000012f", "a1000000-0000-4000-8000-000000000012", 0, "2027-03-21", "2027-03-21", 0, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.WbsLevel, "WBS控制层级示例，不是CPM活动。");
        Add("1.3", "机电安装", "a1000000-0000-4000-8000-000000000013", "a1000000-0000-4000-8000-000000000001", 96, "2027-01-10", "2027-04-15", 55, ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "机电安装工作分组。");
        Add("1.3.1", "桥架与干线", "a1000000-0000-4000-8000-000000000131", "a1000000-0000-4000-8000-000000000013", 42, "2027-01-10", "2027-02-20", 61, ScheduleTaskStatus.InProgress, ScheduleTaskKind.CpmActivity, "电缆桥架及干线安装。");
        Add("1.3.2", "设备就位与接管", "a1000000-0000-4000-8000-000000000132", "a1000000-0000-4000-8000-000000000013", 54, "2027-02-21", "2027-04-15", 36, ScheduleTaskStatus.AtRisk, ScheduleTaskKind.CpmActivity, "设备吊装、定位及机电管线接驳。");
        Add("1.4", "围护与室外工程", "a1000000-0000-4000-8000-000000000014", "a1000000-0000-4000-8000-000000000001", 88, "2027-02-01", "2027-04-29", 36, ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "围护与室外工程工作分组。");
        Add("1.4.1", "屋面围护", "a1000000-0000-4000-8000-000000000141", "a1000000-0000-4000-8000-000000000014", 47, "2027-02-01", "2027-03-19", 42, ScheduleTaskStatus.InProgress, ScheduleTaskKind.CpmActivity, "屋面板及防水节点施工。");
        Add("1.4.2", "室外管网", "a1000000-0000-4000-8000-000000000142", "a1000000-0000-4000-8000-000000000014", 41, "2027-03-20", "2027-04-29", 28, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.CpmActivity, "室外综合管网施工。");
        Add("1.5", "系统调试与移交", "a1000000-0000-4000-8000-000000000015", "a1000000-0000-4000-8000-000000000001", 46, "2027-05-16", "2027-06-30", 0, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.Summary, "系统调试、验收及移交工作分组。");
        Add("1.5.1", "联合调试", "a1000000-0000-4000-8000-000000000151", "a1000000-0000-4000-8000-000000000015", 28, "2027-05-16", "2027-06-12", 0, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.CpmActivity, "Mock CPM活动，等待后续阶段实现逻辑视图。");
        Add("1.5.2", "验收及移交", "a1000000-0000-4000-8000-000000000152", "a1000000-0000-4000-8000-000000000015", 18, "2027-06-13", "2027-06-30", 0, ScheduleTaskStatus.NotStarted, ScheduleTaskKind.CpmActivity, "验收及项目移交。");
        return rows.AsReadOnly();
    }
}
