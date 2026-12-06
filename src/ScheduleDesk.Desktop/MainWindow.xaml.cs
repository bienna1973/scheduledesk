using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.ComponentModel;
using System.Windows.Threading;
using ScheduleDesk.Application;
using ScheduleDesk.Application.CpmDemo;
using ScheduleDesk.Application.Mspdi;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Domain;
using ScheduleDesk.Persistence;
namespace ScheduleDesk.Desktop;
public partial class MainWindow : Window {
    public ShellViewModel ViewModel { get; } = new(new MockProjectContextReader());
    private IInputElement? returnFocus;
    public MainWindow() { InitializeComponent(); DataContext=ViewModel; ViewModel.Dashboard.PropertyChanged+=OnDashboardChanged; PreviewKeyDown+=OnModalKey; Loaded+=InitializeWindowBounds; Closed+=(_,_)=>ViewModel.Dashboard.PropertyChanged-=OnDashboardChanged; }
    public bool NavigateToScheduleTask(TaskId taskId) {
        if(!ViewModel.Schedule.AllRows.Any(row=>row.TaskId==taskId)) return false;
        NavigateToWorkspace("schedule");
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>SchedulePage.RequestTaskLocate(taskId)));
        return true;
    }
    public bool NavigateToRollingTask(RollingTaskId rollingTaskId) {
        if(ViewModel.RollingPlan.FindTask(rollingTaskId) is null) return false;
        NavigateToWorkspace("lookahead");
        return RollingPlanPage.SelectAndBringIntoView(rollingTaskId);
    }
    private void NavigateToWorkspace(string key) {
        var workspace=ViewModel.Workspaces.Single(page=>page.Key==key);
        if(Equals(WorkspaceNav.SelectedItem,workspace)) ViewModel.Navigate(workspace);
        else WorkspaceNav.SelectedItem=workspace;
        PageScroll.ScrollToTop();
    }
    private void InitializeWindowBounds(object sender,RoutedEventArgs e) {
        Loaded-=InitializeWindowBounds;
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
        Width=Math.Min(1600/dpi.DpiScaleX,SystemParameters.WorkArea.Width);
        Height=Math.Min(900/dpi.DpiScaleY,SystemParameters.WorkArea.Height);
    }
    public void OpenChart(DashboardChartKind kind,IInputElement source) { returnFocus=source;ViewModel.Dashboard.Open(kind); }
    private void OnDashboardChanged(object? sender,PropertyChangedEventArgs e) {
        if(e.PropertyName!=nameof(DashboardViewModel.IsExpanded))return;
        if(ViewModel.Dashboard.IsExpanded) { WorkspaceNav.IsEnabled=false;PageScroll.IsEnabled=false;ZoomPicker.IsEnabled=false; Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>ChartDialog.FocusCloseButton())); }
        else { WorkspaceNav.IsEnabled=true;PageScroll.IsEnabled=true;ZoomPicker.IsEnabled=true; if(returnFocus!=null)Keyboard.Focus(returnFocus); }
    }
    private void OnModalKey(object sender,KeyEventArgs e) {
        if(ViewModel.Dashboard.IsExpanded && e.Key==Key.Escape){ViewModel.Dashboard.Close();e.Handled=true;}
    }
    private void OnNavigate(object sender, SelectionChangedEventArgs e) {
        if (DataContext is ShellViewModel vm && WorkspaceNav.SelectedItem is Workspace workspace) {
            vm.NavigateCommand.Execute(workspace); PageScroll.ScrollToTop();
        }
    }
    private void OnZoom(object sender, SelectionChangedEventArgs e) {
        if (DataContext is ShellViewModel vm && ZoomPicker.SelectedItem is ComboBoxItem item)
            vm.UiScale=double.Parse((string)item.Tag,CultureInfo.InvariantCulture);
    }
    private void OnOpenCpmDemo(object sender, RoutedEventArgs e) {
        OpenCpmDemo().ShowDialog();
    }
    public CpmDemoWindow OpenCpmDemo() => new() { Owner = this };
    private void OnOpenSnapshotBrowser(object sender, RoutedEventArgs e) => OpenSnapshotBrowser().Show();
    public SnapshotHistoryBrowserWindow OpenSnapshotBrowser() => new(new SnapshotHistoryBrowserViewModel(new SqliteSnapshotHistoryReaderFactory())) { Owner = this };
    private void OnOpenF1Report(object sender, RoutedEventArgs e) => OpenF1Report().Show();
    public F1MilestoneReportWindow OpenF1Report() => new(new F1MilestoneReportViewModel(new SqliteSnapshotHistoryReaderFactory())) { Owner = this };
    private void OnOpenMspdiPreflight(object sender, RoutedEventArgs e) => OpenMspdiPreflight().Show();
    public MspdiPreflightWindow OpenMspdiPreflight() => new(new MspdiPreflightViewModel()) { Owner = this };
}

