using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
namespace ScheduleDesk.Application;
public enum DashboardChartKind { Progress, Discipline, Risk }
public sealed class DashboardViewModel : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    public MockDashboardData? Data {get;}
    public bool IsAvailable => Data!=null;
    public string Error {get;}="";
    public string Boundary => "Mock · 仅演示：未连接 CPM / F1 / SQLite";
    public string ProgressLabel => Data is null?"—":$"{Data.ActualPercent:0.0}%";
    public string PlanLabel => Data is null?"—":$"计划 {Data.PlannedPercent:0.0}% / 偏差 {Data.Deviation:+0.0;-0.0;0.0} 个百分点";
    public string RemainingLabel => Data is null?"—":$"{Data.RemainingDays} 天";
    public string RiskLabel => Data is null?"—":$"{Data.MilestoneRiskCount:00} 项 / {Data.HighRiskCount} 项高风险";
    public string DecisionLabel => Data is null?"—":$"待处理 {Data.Decisions.Count} 项";
    public string PpcLabel => Data is null?"—":$"{Data.Ppc:0.0}%";
    public string PpcBasis => Data is null?"无数据":$"PPC：{Data.WeeklyCompleted} / {Data.WeeklyCommitted} 项承诺";
    public string PrioritySummary => Data is null?"无数据":$"{Data.Milestones[0].Name} {Data.Milestones[0].Planned:MM.dd} → {Data.Milestones[0].Forecast:MM.dd} / +{Data.Milestones[0].DeviationDays}天 · 决策：{(Data.Decisions.Count==0?"暂无":Data.Decisions[0].Title)}";
    private bool showPlan=true,showActual=true,showForecast=true,expanded;
    private DashboardChartKind chartKind;
    private string filter="全部";
    public bool ShowPlan {get=>showPlan;set{showPlan=value;Notify();}}
    public bool ShowActual {get=>showActual;set{showActual=value;Notify();}}
    public bool ShowForecast {get=>showForecast;set{showForecast=value;Notify();}}
    public bool IsExpanded {get=>expanded;private set{expanded=value;Notify();}}
    public DashboardChartKind ChartKind {get=>chartKind;private set{chartKind=value;Notify();}}
    public string Filter {get=>filter;set{filter=string.IsNullOrEmpty(value)?"全部":value;Notify();Notify(nameof(RelatedItems));}}
    public string ExpandedTitle => ChartKind switch {DashboardChartKind.Progress=>"总体进度 S 曲线",DashboardChartKind.Discipline=>"专业工程进度",_=>"风险等级与关联事项"};
    public string ExpandedMetadata => $"Mock / {(ChartKind==DashboardChartKind.Risk?"风险数量 / 项":ChartKind==DashboardChartKind.Discipline?"专业完成率 / %":"工程量加权完成率 / %")} / Data Date {Data?.DataDate:yyyy-MM-dd}";
    public string Explanation => ChartKind switch {
        DashboardChartKind.Progress=>"总体完成率 = Σ（模拟专业权重 × 专业完成率）。实际线止于Data Date；F1仅为手设情景，无CPM计算。未来数值不属于实绩。",
        DashboardChartKind.Discipline=>"模拟权重："+string.Join("、",Data?.Disciplines.Select(x=>$"{x.Name}{x.Weight:P0}")??[])+"。专业完成率不可算术平均；百分率不是任务数量或照片数量。",
        _=>"风险分布直接汇总本页模拟风险清单；风险等级不等于关键路径或延期概率。节点偏差为两个人工设定日期的日历日差。"};
    public IReadOnlyList<string> Filters => ChartKind switch {
        DashboardChartKind.Progress=>["全部","数据日期之后"],
        DashboardChartKind.Discipline=>["全部","土建工程","机电安装","工艺系统","装修工程"],
        _=>["全部","高风险","中风险","低风险"]};
    public IReadOnlyList<string> RelatedItems {
        get {
            if(Data is null)return ["不具备展示条件"];
            return ChartKind switch {
                DashboardChartKind.Progress=>Data.Trend.Where(x=>Filter!="数据日期之后" || x.Date>=Data.DataDate)
                    .Select(x=>$"{x.Date:yyyy-MM-dd}  |  计划 {x.Plan:0.#}%  /  实际 {Value(x.Actual)}  /  F1 {Value(x.Forecast)}").ToArray(),
                DashboardChartKind.Discipline=>Data.Disciplines.Where(x=>Filter=="全部" || x.Name==Filter)
                    .Select(x=>$"{x.Name}  |  权重 {x.Weight:P0}  /  完成 {x.Actual:0.#}%  /  对总体贡献 {x.Weight*x.Actual:0.00} 个百分点").ToArray(),
                _=>Data.Risks.Where(x=>Filter=="全部" || LevelLabel(x.Level)==Filter)
                    .Select(x=>$"{x.Id} · {x.Title} / {x.Area} / {LevelLabel(x.Level)} · {x.Action}").ToArray()
            };
        }
    }
    public ICommand OpenChartCommand {get;}
    public ICommand CloseChartCommand {get;}
    public DashboardViewModel(IProjectDashboardReader reader,ScheduleDesk.Domain.ProjectContext project) {
        try {var data=reader.Read(project);data.Validate(project);Data=data;}
        catch(ArgumentException e){Error="演示数据不可用："+e.Message;}
        OpenChartCommand=new RelayCommand(p=>Open((DashboardChartKind)(p??DashboardChartKind.Progress)));
        CloseChartCommand=new RelayCommand(_=>Close());
    }
    public void Open(DashboardChartKind kind) {
        if(!IsAvailable || !Enum.IsDefined(kind))return;
        ChartKind=kind;Filter="全部";Notify(nameof(ExpandedTitle));Notify(nameof(ExpandedMetadata));Notify(nameof(Explanation));Notify(nameof(Filters));IsExpanded=true;
    }
    public void Close(){Filter="全部";IsExpanded=false;}
    public static string LevelLabel(RiskLevel l)=>l switch{RiskLevel.High=>"高风险",RiskLevel.Medium=>"中风险",_=>"低风险"};
    private static string Value(double? value)=>value.HasValue?$"{value:0.#}%":"—";
    private void Notify([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}


