using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ScheduleDesk.Domain;
namespace ScheduleDesk.Application;
public interface IProjectContextReader { ProjectContext Read(); }
public sealed class MockProjectContextReader : IProjectContextReader {
    public ProjectContext Read() => new(Guid.Parse("f9dbe0e5-5184-4fd2-9235-3b442f578300"), "SD-DEMO-001", "智能制造厂房工程", "V0（Mock）", new(2026,10,19), "2027.06.30（Mock）", Reliability.Mock);
}
public sealed record SelectionContext(Guid ProjectId, TaskId? TaskId, string NavigationSource);
public sealed record Workspace(string Key, string Number, string Title, string Eyebrow, string Description, string FutureScope);
public sealed class RelayCommand(Action<object?> execute) : ICommand {
    public event EventHandler? CanExecuteChanged { add {} remove {} }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}
public sealed class ShellViewModel : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    public ProjectContext Project { get; }
    public DashboardViewModel Dashboard { get; }
    public ScheduleViewModel Schedule { get; }
    public RollingPlanViewModel RollingPlan { get; }
    public ForecastViewModel Forecast { get; }
    public IReadOnlyList<Workspace> Workspaces { get; } = [
        new("dashboard","01","项目指挥中心","PROJECT INTELLIGENCE / EXECUTIVE DESK","把关键决策放在首页，建立清晰的项目控制视角。","UI-02 · 项目主视觉、S曲线、风险与决策"),
        new("schedule","02","进度计划工作台","MASTER SCHEDULE / WBS + GANTT","任务、施工范围与逻辑关系将在同一工作环境呈现。","UI-03 · WBS、甘特与 Activity Inspector"),
        new("lookahead","03","三周滚动执行中心","FIELD EXECUTION / THREE-WEEK LOOKAHEAD","第一周兑现承诺，第二周消除约束，第三周前瞻风险。","UI-04 · 三周分区、约束与上下文导航"),
        new("forecast","04","F1 / F2 工期分析","SCHEDULE SCENARIOS / F1 + F2","明确区分自然预测与独立候选情景的控制边界。","UI-05 · 情景展示；计算与发布尚未实现"),
        new("field","05","现场进度与照片","FIELD RECORDS / PHOTO EVIDENCE","实绩记录与照片核验将在统一任务上下文中呈现。","UI-06 · 草稿校验、本地预览与证据状态")
    ];
    private Workspace current;
    public Workspace Current { get => current; private set { current=value; Notify(); } }
    public SelectionContext Selection { get; private set; }
    private double uiScale=1;
    public double UiScale { get=>uiScale; set { uiScale=Math.Clamp(value,.8,1.25); Notify(); } }
    public ICommand NavigateCommand { get; }
    public ShellViewModel(IProjectContextReader reader) {
        Project=reader.Read(); Dashboard=new(new MockDashboardDataProvider(),Project); current=Workspaces[0]; Selection=new(Project.Id,null,current.Key);
        RollingPlan=new(new MockRollingPlanReader(),Project,new MockScheduleReader(),new MockRollingConstraintReader());
        Schedule=new(new MockScheduleReader(),Project.Id,Project.DataDate,SelectTask,RollingPlan.FindTasksForScheduleTask);
        Forecast=new(new MockForecastScenarioReader(),Project);
        NavigateCommand=new RelayCommand(p=>Navigate(p as Workspace ?? throw new ArgumentException("Workspace required")));
    }
    public void Navigate(Workspace page) {
        if (!Workspaces.Contains(page)) throw new ArgumentException("Unknown workspace");
        Current=page; Selection=Selection with { NavigationSource=page.Key }; Notify(nameof(Selection));
    }
    public void SelectTask(TaskId taskId) {
        Selection=Selection with { TaskId=taskId, NavigationSource=Current.Key }; Notify(nameof(Selection));
    }
    private void Notify([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}

