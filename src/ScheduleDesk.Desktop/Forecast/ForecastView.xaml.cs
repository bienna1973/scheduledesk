using System.Windows.Controls;
using System.Windows;
using System.Windows.Threading;
using ScheduleDesk.Application;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Desktop.Forecast;

public partial class ForecastView : UserControl
{
    public MilestoneDateChart Chart => MilestoneChart;
    public ResourceLoadChart ResourceChart => ResourceLoadChart;
    public TabControl AnalysisTabs => ScenarioAnalysisTabs;
    public ScrollViewer PageViewport => ForecastPageScroll;
    public DataGrid MilestoneTable => MilestoneGrid;
    public DataGrid ConstraintTable => ScenarioConstraintGrid;
    public DataGrid RiskTable => RiskScenarioGrid;
    public ScrollViewer TimelineViewport => TimelineScroll;
    public ForecastView() => InitializeComponent();
    private void OnForecastLoaded(object sender, RoutedEventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
    {
        if (DataContext is ForecastViewModel vm && TimelineScroll.ViewportWidth > 200) vm.FitTimelineRange(TimelineScroll.ViewportWidth);
    }));
    private void OnForecastSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is ForecastViewModel vm && TimelineScroll.ViewportWidth > 200) vm.SetTimelineViewport(TimelineScroll.ViewportWidth);
    }

    public bool NavigateToDriverTask(ForecastDriverViewModel driver)
    {
        if (driver.TaskId is not { } taskId)
        {
            SetDriverFeedback("此驱动因素没有有效的CPM TaskId引用，未执行跳转。");
            return false;
        }
        if (Window.GetWindow(this) is not MainWindow window || !window.NavigateToScheduleTask(taskId))
        {
            SetDriverFeedback($"目标TaskId {taskId.Value:D}不存在或当前不可定位，未跳转到其他任务。");
            return false;
        }
        ClearDriverFeedback();
        return true;
    }

    public bool ShowDriverResource(ForecastDriverViewModel driver)
    {
        if (DataContext is not ForecastViewModel vm || !vm.SelectDriverResource(driver) || driver.ResourceId is not { } resourceId || !ResourceChart.SelectResource(resourceId))
        {
            SetDriverFeedback("此驱动因素的资源引用缺失或失效，未切换到其他资源。");
            return false;
        }
        ScenarioAnalysisTabs.SelectedIndex = 1;
        ForecastPageScroll.ScrollToEnd();
        ClearDriverFeedback();
        return true;
    }

    public bool ShowDriverConstraint(ForecastDriverViewModel driver)
    {
        if (DataContext is not ForecastViewModel vm || !vm.SelectDriverConstraint(driver) || driver.ConstraintId is not { } constraintId ||
            vm.SelectedConstraints.FirstOrDefault(item => item.Id == constraintId && item.ScenarioId == driver.ScenarioId) is not { } constraint)
        {
            SetDriverFeedback("此驱动因素的施工条件引用缺失或失效，未切换到其他条件。");
            return false;
        }
        ScenarioAnalysisTabs.SelectedIndex = 3;
        ConstraintTable.SelectedItem = constraint;
        ConstraintTable.ScrollIntoView(constraint);
        ForecastPageScroll.ScrollToEnd();
        ClearDriverFeedback();
        return true;
    }

    private void OnDriverLocateTask(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ForecastDriverViewModel driver }) NavigateToDriverTask(driver);
    }
    private void OnDriverShowResource(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ForecastDriverViewModel driver }) ShowDriverResource(driver);
    }
    private void OnDriverShowConstraint(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ForecastDriverViewModel driver }) ShowDriverConstraint(driver);
    }
    private void OnRiskShowDriver(object sender, RoutedEventArgs e)
        => ShowRiskDriver();
    public bool ShowRiskDriver(ForecastRiskViewModel? selectedRisk = null)
    {
        if (DataContext is not ForecastViewModel vm || (selectedRisk ?? vm.SelectedRisk) is not { } risk || !vm.SelectRiskDriver(risk))
        {
            SetRiskFeedback("当前风险没有本方案内有效的DriverId引用，未切换到其他因素。");
            return false;
        }
        ScenarioAnalysisTabs.SelectedIndex = 4;
        ForecastPageScroll.ScrollToEnd();
        ClearRiskFeedback();
        return true;
    }
    private void OnRiskShowConstraint(object sender, RoutedEventArgs e)
        => ShowRiskConstraint();
    public bool ShowRiskConstraint(ForecastRiskViewModel? selectedRisk = null)
    {
        if (DataContext is not ForecastViewModel vm || (selectedRisk ?? vm.SelectedRisk) is not { } risk || !vm.SelectRiskConstraint(risk) || risk.ConstraintId is not { } id ||
            vm.SelectedConstraints.FirstOrDefault(item => item.Id == id && item.ScenarioId == risk.ScenarioId) is not { } constraint)
        {
            SetRiskFeedback("当前风险没有本方案内有效的ConstraintId引用，未切换到其他条件。");
            return false;
        }
        ScenarioAnalysisTabs.SelectedIndex = 3;
        ConstraintTable.SelectedItem = constraint;
        ConstraintTable.ScrollIntoView(constraint);
        ForecastPageScroll.ScrollToEnd();
        ClearRiskFeedback();
        return true;
    }
    private void SetRiskFeedback(string message)
    {
        RiskActionFeedback.Text = message;
        RiskActionFeedback.Visibility = Visibility.Visible;
    }
    private void ClearRiskFeedback() => RiskActionFeedback.Visibility = Visibility.Collapsed;
    private void SetDriverFeedback(string message)
    {
        if (DriverActionFeedback is null) return;
        DriverActionFeedback.Text = message;
        DriverActionFeedback.Visibility = Visibility.Visible;
    }
    private void ClearDriverFeedback()
    {
        if (DriverActionFeedback is not null) DriverActionFeedback.Visibility = Visibility.Collapsed;
    }
}
