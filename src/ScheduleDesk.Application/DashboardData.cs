using ScheduleDesk.Domain;
namespace ScheduleDesk.Application;
public enum RiskLevel { High, Medium, Low }
public sealed record DisciplineProgress(string Name, double Weight, double Actual);
public sealed record TrendPoint(DateOnly Date, double Plan, double? Actual, double? Forecast);
public sealed record DashboardRisk(string Id, string Title, RiskLevel Level, string Area, string Action);
public sealed record DashboardMilestone(string Name, DateOnly Planned, DateOnly Forecast) {
    public int DeviationDays => Forecast.DayNumber-Planned.DayNumber;
}
public sealed record DashboardDecision(string Title, string Owner, string Deadline, string RelatedRiskId);
public sealed record MockDashboardData(
    Guid ProjectId, DateOnly DataDate, string ProjectName, string Location, string Summary,
    DateOnly ContractDate, int RemainingDays, int WeeklyCommitted, int WeeklyCompleted,
    IReadOnlyList<DisciplineProgress> Disciplines, IReadOnlyList<TrendPoint> Trend,
    IReadOnlyList<DashboardRisk> Risks, IReadOnlyList<DashboardMilestone> Milestones,
    IReadOnlyList<DashboardDecision> Decisions) {
    public string Source => "MockDashboardData / 手工设定的演示读模型";
    public string Unit => "工程量加权完成率 %";
    public Reliability Reliability => Reliability.Mock;
    public double ActualPercent => Disciplines.Sum(x=>x.Weight*x.Actual);
    public double PlannedPercent => Trend.Single(x=>x.Date==DataDate).Plan;
    public double Deviation => ActualPercent-PlannedPercent;
    public double Ppc => WeeklyCommitted==0?0:100.0*WeeklyCompleted/WeeklyCommitted;
    public int HighRiskCount => Risks.Count(x=>x.Level==RiskLevel.High);
    public int MilestoneRiskCount => Milestones.Count(x=>x.DeviationDays>0);
    public void Validate(ProjectContext project) {
        if(ProjectId!=project.Id || DataDate!=project.DataDate || ProjectName!=project.Name)
            throw new ArgumentException("项目或数据日期与Shell不一致");
        if(Disciplines.Count==0 || Disciplines.Any(x=>string.IsNullOrWhiteSpace(x.Name) || !double.IsFinite(x.Weight) || x.Weight<=0 || !Percent(x.Actual)) ||
            Math.Abs(Disciplines.Sum(x=>x.Weight)-1)>.000001)
            throw new ArgumentException("模拟权重须为正且总和为100%，完成率须为0～100");
        if(RemainingDays<0 || WeeklyCommitted<=0 || WeeklyCompleted<0 || WeeklyCompleted>WeeklyCommitted)
            throw new ArgumentException("演示工期或周承诺数量无效");
        if(Trend.Count<2 || Trend.Select(x=>x.Date).Distinct().Count()!=Trend.Count || !Trend.SequenceEqual(Trend.OrderBy(x=>x.Date)) ||
            Trend.Any(x=>!Percent(x.Plan) || x.Actual is double a && (!Percent(a) || x.Date>DataDate) ||
            x.Forecast is double f && (!Percent(f) || x.Date<DataDate)) ||
            Trend.Count(x=>x.Date==DataDate)!=1)
            throw new ArgumentException("S曲线日期/范围无效或实际值越过Data Date");
        var cutoff=Trend.Single(x=>x.Date==DataDate);
        if(cutoff.Actual is not double actual || Math.Abs(actual-ActualPercent)>.000001 || cutoff.Forecast!=cutoff.Actual)
            throw new ArgumentException("实际截止点与加权KPI或预测起点不一致");
        if(Risks.Select(x=>x.Id).Distinct().Count()!=Risks.Count || Risks.Any(x=>!Enum.IsDefined(x.Level)) ||
            Decisions.Any(x=>!Risks.Any(r=>r.Id==x.RelatedRiskId)) || Milestones.Count==0)
            throw new ArgumentException("风险/节点/决策关联无效");
    }
    private static bool Percent(double value)=>double.IsFinite(value) && value>=0 && value<=100;
}
public interface IProjectDashboardReader { MockDashboardData Read(ProjectContext project); }
public sealed class MockDashboardDataProvider : IProjectDashboardReader {
    public MockDashboardData Read(ProjectContext p) => new(
        p.Id,p.DataDate,p.Name,"华东示范园区 · A / B区（Mock）","工业厂房 / 施工总承包 / 示范项目",
        new(2027,6,30),254,58,48,
        Array.AsReadOnly(new[]{new DisciplineProgress("土建工程",.45,82),new("机电安装",.25,68),new("工艺系统",.20,55),new("装修工程",.10,36)}),
        Array.AsReadOnly(new[]{
            new TrendPoint(new(2026,3,1),0,0,null),new(new(2026,5,1),12,10,null),
            new(new(2026,7,1),35,31,null),new(new(2026,9,1),58,53,null),
            new(p.DataDate,72,68.5,68.5),new(new(2026,12,1),82,null,77),
            new(new(2027,3,1),93,null,89),new(new(2027,6,30),100,null,98),
            new(new(2027,7,18),100,null,100)}),
        Array.AsReadOnly(new[]{
            new DashboardRisk("R01","钢结构工作面交接",RiskLevel.High,"A区","确认交接责任与移交日期"),
            new("R02","主设备交付窗口",RiskLevel.High,"动力站","复核采购到货假设"),
            new("R03","机电综合图待确认",RiskLevel.Medium,"B区","协调设计确认"),
            new("R04","分区吊装资源",RiskLevel.Medium,"A区","核对吊装准备"),
            new("R05","调试接口清单",RiskLevel.Low,"全场","跟踪接口状态"),
            new("R06","装饰样板确认",RiskLevel.Low,"B区","安排样板审查")}),
        Array.AsReadOnly(new[]{
            new DashboardMilestone("厂房主体封顶",new(2026,11,18),new(2026,11,24)),
            new("机电安装完成",new(2027,3,31),new(2027,4,12)),
            new("合同竣工节点",new(2027,6,30),new(2027,7,18))}),
        Array.AsReadOnly(new[]{
            new DashboardDecision("确认钢结构移交窗口","施工经理","10.23（Mock）","R01"),
            new("复核设备交付假设","采购负责人","10.24（Mock）","R02"),
            new("协调机电综合图确认","设计协调人","10.26（Mock）","R03")}));
}

