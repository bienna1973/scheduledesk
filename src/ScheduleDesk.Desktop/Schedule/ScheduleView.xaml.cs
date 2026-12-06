using System.Globalization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Desktop.Schedule;

public partial class ScheduleView : UserControl
{
    private ScheduleScrollCoordinator? scrollCoordinator;
    private ScheduleViewModel? observedViewModel;
    private bool inspectorSnapshotQueued;
    private TaskId? pendingLocateTaskId;
    private double inspectorExpandedHeight = 184;
    public ScheduleView()
    {
        InitializeComponent();
        RefreshGanttScaleState();
        DataContextChanged += (_, _) => ObserveViewModel(DataContext as ScheduleViewModel);
        Unloaded += (_, _) => { scrollCoordinator?.Dispose(); scrollCoordinator = null; ObserveViewModel(null); };
    }

    private void ObserveViewModel(ScheduleViewModel? viewModel)
    {
        if (observedViewModel is not null)
        {
            observedViewModel.PropertyChanged -= OnScheduleStateChanged;
            observedViewModel.Inspector.PropertyChanged -= OnInspectorStateChanged;
        }
        observedViewModel = viewModel;
        if (observedViewModel is not null)
        {
            observedViewModel.PropertyChanged += OnScheduleStateChanged;
            observedViewModel.Inspector.PropertyChanged += OnInspectorStateChanged;
            ApplyInspectorLayout();
        }
        SynchronizeSelection();
    }

    private void OnInspectorStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActivityInspectorViewModel.IsExpanded)) ApplyInspectorLayout();
    }

    private void ApplyInspectorLayout()
    {
        if (ScheduleRootGrid is null || observedViewModel is null || ScheduleRootGrid.RowDefinitions.Count < 5) return;
        var row = ScheduleRootGrid.RowDefinitions[4];
        row.MinHeight = observedViewModel.Inspector.IsExpanded ? 132 : 62;
        row.Height = new GridLength(observedViewModel.Inspector.IsExpanded ? inspectorExpandedHeight : 62);
        if (InspectorSplitter is not null) InspectorSplitter.Visibility = observedViewModel.Inspector.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInspectorSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (observedViewModel?.Inspector.IsExpanded == true && ScheduleRootGrid.RowDefinitions.Count > 4)
            inspectorExpandedHeight = Math.Clamp(ScheduleRootGrid.RowDefinitions[4].ActualHeight, 132, 360);
    }

    private void OnInspectorPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (observedViewModel?.Inspector.IsExpanded == true && ScheduleRootGrid.RowDefinitions.Count > 4 &&
            ScheduleRootGrid.RowDefinitions[4].ActualHeight >= 132)
            inspectorExpandedHeight = Math.Clamp(ScheduleRootGrid.RowDefinitions[4].ActualHeight, 132, 360);
    }

    private void OnScheduleStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScheduleViewModel.SelectedTaskId) && pendingLocateTaskId is { } pending && observedViewModel?.SelectedTaskId != pending)
            CancelPendingLocate();
        if (e.PropertyName == nameof(ScheduleViewModel.SelectedVisibleTask))
        {
            SynchronizeSelection();
            if (observedViewModel?.SelectedVisibleTask is not null) TaskLocateFeedback.Visibility = Visibility.Collapsed;
            RequestInspectorVisibilitySnapshot();
        }
    }

    private void SynchronizeSelection()
    {
        var row = observedViewModel?.SelectedVisibleTask;
        if (!ReferenceEquals(TaskGrid.SelectedItem, row)) TaskGrid.SetCurrentValue(DataGrid.SelectedItemProperty, row);
    }

    private void OnTaskGridLoaded(object sender, RoutedEventArgs e)
    {
        ObserveViewModel(DataContext as ScheduleViewModel);
        scrollCoordinator?.Dispose();
        if (FindVisualChild<ScrollViewer>(TaskGrid) is { } wbsScroll)
            scrollCoordinator = new(wbsScroll, GanttScroll);
        UpdateRelationshipViewport();
        RequestInspectorVisibilitySnapshot();
    }

    private void OnGanttScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, GanttScroll))
        {
            GanttAxisScroll.ScrollToHorizontalOffset(GanttScroll.HorizontalOffset);
            UpdateRelationshipViewport();
            RequestInspectorVisibilitySnapshot();
        }
    }

    private void OnTaskGridScrollChanged(object sender, ScrollChangedEventArgs e) => RequestInspectorVisibilitySnapshot();
    private void OnTaskGridSizeChanged(object sender, SizeChangedEventArgs e) => RequestInspectorVisibilitySnapshot();

    private void RequestInspectorVisibilitySnapshot()
    {
        if (inspectorSnapshotQueued || !IsLoaded) return;
        inspectorSnapshotQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            inspectorSnapshotQueued = false;
            if (DataContext is not ScheduleViewModel viewModel || !TaskGrid.IsLoaded) return;
            var bodyTop = TaskGrid.ColumnHeaderHeight;
            var body = new Rect(0, bodyTop, TaskGrid.ActualWidth,
                Math.Max(0, TaskGrid.ActualHeight - bodyTop - SystemParameters.HorizontalScrollBarHeight));
            var viewportIds = new List<TaskId>();
            foreach (var row in viewModel.VisibleRows)
            {
                if (TaskGrid.ItemContainerGenerator.ContainerFromItem(row) is not DataGridRow container || !container.IsVisible) continue;
                try
                {
                    var bounds = container.TransformToAncestor(TaskGrid).TransformBounds(new Rect(container.RenderSize));
                    if (bounds.IntersectsWith(body)) viewportIds.Add(row.TaskId);
                }
                catch (InvalidOperationException) { }
            }
            viewModel.Inspector.SetViewportTaskIds(viewportIds);
        }));
    }

    private void UpdateRelationshipViewport()
    {
        GanttSurface.SetRelationshipViewport(new Rect(
            GanttScroll.HorizontalOffset, GanttScroll.VerticalOffset, GanttScroll.ViewportWidth, GanttScroll.ViewportHeight));
        GanttAxis.SetRelationshipViewport(new Rect(
            GanttAxisScroll.HorizontalOffset, 0, GanttAxisScroll.ViewportWidth, GanttAxisScroll.ViewportHeight));
    }

    private void OnGanttTaskInvoked(object sender, GanttTaskInvokedEventArgs e)
    {
        if (DataContext is ScheduleViewModel viewModel) viewModel.SelectTask(e.TaskId);
    }

    private void OnLocateTask(object sender, RoutedEventArgs e)
    {
        if (DataContext is ScheduleViewModel viewModel && viewModel.SelectedTaskId is { } id) RequestTaskLocate(id);
    }
    private void OnRevealLocateTask(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ScheduleViewModel viewModel || viewModel.SelectedTaskId is not { } id) return;
        if (viewModel.IsHiddenByFilter(id))
        {
            if (!viewModel.TemporarilyRevealTaskFromFilters(id)) { ShowLocateError("无法调整筛选条件，未执行定位。"); return; }
            SyncStatusFilterPicker(viewModel.StatusFilter);
        }
        pendingLocateTaskId = null;
        PendingShowAndLocateButton.Visibility = Visibility.Collapsed;
        CancelPendingLocateButton.Visibility = Visibility.Collapsed;
        viewModel.SelectTask(id);
        LocateRevealedTask(viewModel, id);
    }
    private void OnInspectorRelationLocate(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskId taskId }) RequestTaskLocate(taskId);
        else ShowLocateError("关系目标缺少有效的稳定TaskId，未执行定位。");
    }

    private void OnRelatedRollingTaskLocate(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RollingTaskId rollingTaskId } && Window.GetWindow(this) is MainWindow window && window.NavigateToRollingTask(rollingTaskId)) return;
        ShowLocateError("关联三周执行项已不存在，未执行跳转。");
    }
    private void OnConfirmPendingLocate(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ScheduleViewModel viewModel || pendingLocateTaskId is not { } id) return;
        if (!viewModel.AllRows.Any(row => row.TaskId == id)) { CancelPendingLocate(); ShowLocateError("关系目标已不存在，未执行定位。"); return; }
        if (viewModel.IsHiddenByFilter(id) && !viewModel.TemporarilyRevealTaskFromFilters(id))
        { CancelPendingLocate(); ShowLocateError("无法临时调整筛选条件，未执行定位。"); return; }
        pendingLocateTaskId = null;
        PendingShowAndLocateButton.Visibility = Visibility.Collapsed;
        CancelPendingLocateButton.Visibility = Visibility.Collapsed;
        SyncStatusFilterPicker(viewModel.StatusFilter);
        viewModel.SelectTask(id);
        LocateRevealedTask(viewModel, id);
    }
    private void OnCancelPendingLocate(object sender, RoutedEventArgs e) => CancelPendingLocate();
    private void OnRestorePreviousFilters(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ScheduleViewModel viewModel || !viewModel.RestorePreviousFilters()) return;
        SyncStatusFilterPicker(viewModel.StatusFilter);
        TaskLocateFeedback.Text = "原搜索与状态筛选已恢复；工作项身份仍保留。";
        TaskLocateFeedback.Visibility = Visibility.Visible;
    }
    private void OnInspectorToggle(object sender, RoutedEventArgs e)
    {
        if (DataContext is ScheduleViewModel viewModel) viewModel.Inspector.ToggleExpanded();
    }

    private void OnShowRelatedRollingTasks(object sender, RoutedEventArgs e)
    {
        InspectorTaskInfoScroll.ScrollToEnd();
    }

    public void RequestTaskLocate(TaskId taskId)
    {
        if (DataContext is not ScheduleViewModel viewModel) return;
        if (!viewModel.AllRows.Any(row => row.TaskId == taskId))
        {
            ShowLocateError($"关系目标 TaskId {taskId.Value:D} 不存在，未更改当前选择。");
            return;
        }
        viewModel.SelectTask(taskId);
        if (viewModel.IsHiddenByFilter(taskId))
        {
            pendingLocateTaskId = taskId;
            TaskLocateFeedback.Text = "目标被当前搜索或状态筛选隐藏。确认“显示并定位”后将临时调整必要条件；取消不会修改筛选。";
            TaskLocateFeedback.Visibility = Visibility.Visible;
            PendingShowAndLocateButton.Visibility = Visibility.Visible;
            CancelPendingLocateButton.Visibility = Visibility.Visible;
            return;
        }
        pendingLocateTaskId = null;
        PendingShowAndLocateButton.Visibility = Visibility.Collapsed;
        CancelPendingLocateButton.Visibility = Visibility.Collapsed;
        LocateRevealedTask(viewModel, taskId);
    }

    private void LocateRevealedTask(ScheduleViewModel viewModel, TaskId taskId)
    {
        if (!viewModel.RevealTask(taskId))
        {
            ShowLocateError("目标仍不可见，未执行甘特定位。请检查当前筛选条件。");
            return;
        }
        viewModel.SelectTask(taskId);
        TaskLocateFeedback.Visibility = Visibility.Collapsed;
        TaskGrid.UpdateLayout();
        if (viewModel.VisibleRows.FirstOrDefault(row => row.TaskId == taskId) is not { } row) return;
        TaskGrid.ScrollIntoView(row);
        GanttSurface.LocateTask(GanttScroll, row);
    }

    private void CancelPendingLocate()
    {
        pendingLocateTaskId = null;
        if (PendingShowAndLocateButton is not null) PendingShowAndLocateButton.Visibility = Visibility.Collapsed;
        if (CancelPendingLocateButton is not null) CancelPendingLocateButton.Visibility = Visibility.Collapsed;
        if (TaskLocateFeedback is not null) TaskLocateFeedback.Visibility = Visibility.Collapsed;
    }

    private void ShowLocateError(string message)
    {
        TaskLocateFeedback.Text = message;
        TaskLocateFeedback.Visibility = Visibility.Visible;
    }

    private void SyncStatusFilterPicker(ScheduleTaskStatus? status)
    {
        for (var i = 0; i < StatusFilterPicker.Items.Count; i++)
        {
            if (StatusFilterPicker.Items[i] is not ComboBoxItem item) continue;
            var candidate = item.Tag is string tag && Enum.TryParse<ScheduleTaskStatus>(tag, out var parsed) ? parsed : (ScheduleTaskStatus?)null;
            if (candidate != status) continue;
            StatusFilterPicker.SelectedIndex = i;
            return;
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private void OnGanttZoomIn(object sender, RoutedEventArgs e)
    {
        GanttSurface.ZoomBy(GanttScroll, 1.25);
        RefreshGanttScaleState();
    }

    private void OnGanttZoomOut(object sender, RoutedEventArgs e)
    {
        GanttSurface.ZoomBy(GanttScroll, 1 / 1.25);
        RefreshGanttScaleState();
    }

    private void OnGanttPreset(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<GanttTimePreset>(tag, out var preset)) return;
        GanttSurface.SetTimeScaleAnchored(GanttScroll, GanttTimeScale.For(preset));
        RefreshGanttScaleState();
    }

    private void OnGanttFitProject(object sender, RoutedEventArgs e)
    {
        GanttSurface.FitToProjectRange(GanttScroll);
        RefreshGanttScaleState();
    }

    private void OnGanttPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewport) return;
        var pointer = e.GetPosition(viewport).X;
        if (!GanttSurface.ApplyWheelZoom(viewport, e.Delta, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), pointer)) return;
        e.Handled = true;
        RefreshGanttScaleState();
    }

    private void OnGanttPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (GanttWorkspaceLabel is null || GanttFitProject is null) return;
        var compact = e.NewSize.Width < 390;
        GanttWorkspaceLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        GanttFitProject.Content = compact ? "适应" : "适应项目";
        GanttFitProject.MinWidth = compact ? 34 : 22;
        GanttScaleLabel.Margin = compact ? new Thickness(3, 0, 3, 0) : new Thickness(5, 0, 5, 0);
    }

    private void RefreshGanttScaleState()
    {
        if (GanttSurface is null || GanttScaleLabel is null) return;
        GanttScaleLabel.Text = $"{GanttSurface.PixelsPerDay:0.#} DIP/日";
        foreach (var (button, preset) in new[]
        {
            (ScaleDayButton, GanttTimePreset.Day), (ScaleWeekButton, GanttTimePreset.Week),
            (ScaleMonthButton, GanttTimePreset.Month), (ScaleQuarterButton, GanttTimePreset.Quarter)
        })
        {
            var isActive = Math.Abs(GanttSurface.PixelsPerDay - GanttTimeScale.For(preset)) < 0.001;
            button.Background = isActive ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 241, 241)) : System.Windows.Media.Brushes.White;
            button.BorderBrush = isActive ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 153, 156)) : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 224, 228));
        }
    }

    private void OnTaskSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not ScheduleViewModel viewModel) return;
        if (e.AddedItems.OfType<ScheduleTaskRowViewModel>().FirstOrDefault() is { } row && row.TaskId != viewModel.SelectedTaskId)
            viewModel.SelectTask(row.TaskId);
    }

    private void OnStatusFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not ScheduleViewModel viewModel || sender is not ComboBox { SelectedItem: ComboBoxItem item }) return;
        var status = item.Tag is string tag && Enum.TryParse<ScheduleTaskStatus>(tag, out var parsed) ? parsed : (ScheduleTaskStatus?)null;
        viewModel.StatusFilter = status;
    }
}

public sealed class WbsIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(Math.Max(0, System.Convert.ToInt32(value, culture)) * 18, 0, 0, 0);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class HasChildrenVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Hidden;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int count && count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
