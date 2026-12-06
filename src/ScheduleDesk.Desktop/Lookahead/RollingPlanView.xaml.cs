using System.Windows;
using System.Windows.Controls;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Desktop.Lookahead;

public partial class RollingPlanView : UserControl
{
    private bool stacked;
    private bool layoutInitialized;

    public RollingPlanView() => InitializeComponent();

    private void OnShowMainPlan(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RollingTaskCardViewModel rollingTask } button ||
            button.Tag is not TaskId scheduleTaskId || !rollingTask.HasRelatedScheduleTask)
        {
            SetCrossWorkspaceFeedback("此执行项未关联有效的主计划工作项，未执行跳转。");
            return;
        }

        if (DataContext is RollingPlanViewModel viewModel) viewModel.SelectTask(rollingTask.Id);
        if (Window.GetWindow(this) is not MainWindow window || !window.NavigateToScheduleTask(scheduleTaskId))
            SetCrossWorkspaceFeedback("关联的主计划 TaskId 不存在，未改变当前主计划选择。");
    }

    public bool SelectAndBringIntoView(RollingTaskId id)
    {
        if (DataContext is not RollingPlanViewModel viewModel || !viewModel.SelectTask(id)) return false;
        if (!viewModel.IsSelectedTaskVisible)
        {
            SetCrossWorkspaceFeedback("执行项已选中，但被当前搜索或状态筛选隐藏；原筛选已保留。");
            return true;
        }

        SetCrossWorkspaceFeedback(string.Empty);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            foreach (var listName in new[] { "WeekOneTaskList", "WeekTwoTaskList", "WeekThreeTaskList" })
            {
                if (FindName(listName) is not ItemsControl list || list.ItemContainerGenerator.ContainerFromItem(viewModel.SelectedTask) is not DependencyObject container) continue;
                if (FindVisualButton(container) is { } button) button.BringIntoView();
                break;
            }
        }));
        return true;
    }

    private void SetCrossWorkspaceFeedback(string message)
    {
        if (FindName("CrossWorkspaceFeedback") is not TextBlock feedback) return;
        feedback.Text = message;
        feedback.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Button? FindVisualButton(DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is Button button) return button;
            if (FindVisualButton(child) is { } nested) return nested;
        }
        return null;
    }

    private void OnResponsiveSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RollingWeeksGrid is null) return;
        bool useStacked = ActualWidth < 900;
        if (layoutInitialized && useStacked == stacked) return;
        layoutInitialized = true;
        stacked = useStacked;

        WeekOneColumn.Width = useStacked ? new GridLength(1, GridUnitType.Star) : new GridLength(40, GridUnitType.Star);
        WeekTwoColumn.Width = useStacked ? new GridLength(0) : new GridLength(32, GridUnitType.Star);
        WeekThreeColumn.Width = useStacked ? new GridLength(0) : new GridLength(28, GridUnitType.Star);
        for (int row = 0; row < RollingWeeksGrid.RowDefinitions.Count; row++)
            RollingWeeksGrid.RowDefinitions[row].Height = useStacked || row == 0
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);

        Grid.SetColumn(WeekOnePanel, 0);
        Grid.SetColumn(WeekTwoPanel, useStacked ? 0 : 1);
        Grid.SetColumn(WeekThreePanel, useStacked ? 0 : 2);
        Grid.SetRow(WeekOnePanel, 0);
        Grid.SetRow(WeekTwoPanel, useStacked ? 1 : 0);
        Grid.SetRow(WeekThreePanel, useStacked ? 2 : 0);
        RollingWeeksGrid.Height = useStacked ? 990 : 430;
        WeekOnePanel.Margin = useStacked ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 7, 0);
        WeekTwoPanel.Margin = useStacked ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 7, 0);
        WeekThreePanel.Margin = new Thickness(0);
    }
}
