using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Dashboard;
using ScheduleDesk.Desktop.Lookahead;
using ScheduleDesk.Desktop.Schedule;

internal static class Ux13VisualChecks
{
    public static void Run(MainWindow window, Action<bool, string> check, Action pump)
    {
        var app = Application.Current ?? throw new InvalidOperationException("WPF Application is unavailable.");
        foreach (var (key, color) in new[]
        {
            ("Ux13Navy", "#FF0B1927"), ("Ux13Steel", "#FF17384A"), ("Ux13Ink", "#FF102736"),
            ("Ux13Canvas", "#FFEEF2F4"), ("Ux13Paper", "#FFFFFFFF"), ("Ux13Mist", "#FFE3EBEF"),
            ("Ux13Teal", "#FF0B8D98"), ("Ux13Blue", "#FF38627C"), ("Ux13Amber", "#FFDA914C"),
            ("Ux13Red", "#FFC95150"), ("Ux13Line", "#FFDCE4E9")
        })
        {
            var brush = (SolidColorBrush)app.FindResource(key);
            check(brush.Color.ToString() == color, $"UX-1.3 shared token {key} matches the approved visual baseline");
        }

        var shell = window.ViewModel;
        check(((TextBlock)window.FindName("CandidateStatus")).Text.Contains("UX-1.3-FROZEN") &&
              ((TextBlock)window.FindName("CandidateFooterStatus")).Text.Contains("UX-1.3-FROZEN"),
            "UX-1.3 screens identify the approved frozen visual standard");
        var zoom = (ComboBox)window.FindName("ZoomPicker");
        var nav = (ListBox)window.FindName("WorkspaceNav");
        window.WindowState = WindowState.Normal;

        foreach (var size in new[] { (1600, 900), (1280, 720), (1920, 1080) })
        foreach (var scale in new[] { .8, 1.0, 1.25 })
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            window.Width = size.Item1 / dpi.DpiScaleX;
            window.Height = size.Item2 / dpi.DpiScaleY;
            zoom.SelectedIndex = scale == .8 ? 0 : scale == 1 ? 1 : 2;
            pump();

            nav.SelectedIndex = 0; pump();
            var dashboard = (DashboardView)window.FindName("DashboardPage");
            var chart = (ProgressTrendChart)dashboard.FindName("TrendChart");
            var side = (Grid)dashboard.FindName("SideCharts");
            var trendPanel = (Border)dashboard.FindName("TrendPanel");
            var hero = (Border)dashboard.FindName("Hero");
            var pageScroll = (ScrollViewer)window.FindName("PageScroll");
            bool dominantCurve = dashboard.ActualWidth < 570
                ? Grid.GetRow(side) > Grid.GetRow(trendPanel)
                : chart.ActualWidth > side.ActualWidth;
            check(hero.ActualHeight >= 180 && dominantCurve,
                $"UX-1.3 dashboard has a solid industrial hero and dominant S-curve at {size.Item1}x{size.Item2} / {scale:0.##} (hero={hero.ActualHeight:0.0}, curve={chart.ActualWidth:0.0}, side={side.ActualWidth:0.0})");
            check(pageScroll.ExtentWidth <= pageScroll.ViewportWidth + .5,
                $"UX-1.3 dashboard remains within horizontal viewport at {size.Item1}x{size.Item2} / {scale:0.##}");

            nav.SelectedIndex = 1; pump();
            var schedule = (ScheduleView)window.FindName("SchedulePage");
            var scheduleToolbar = (StackPanel)schedule.FindName("GanttToolbar");
            var inspector = (Border)schedule.FindName("ActivityInspectorPanel");
            var taskGrid = (DataGrid)schedule.FindName("TaskGrid");
            var gantt = (Border)schedule.FindName("GanttPanel");
            var splitter = (GridSplitter)schedule.FindName("WbsSplitter");
            check(taskGrid.IsVisible && gantt.IsVisible && splitter.IsVisible && inspector.IsVisible && scheduleToolbar.IsVisible,
                $"UX-1.3 schedule workface retains WBS, Gantt, adjustable splitter, and Inspector at {size.Item1}x{size.Item2} / {scale:0.##}");

            nav.SelectedIndex = 2; pump();
            var lookahead = (RollingPlanView)window.FindName("RollingPlanPage");
            var weeks = (Grid)lookahead.FindName("RollingWeeksGrid");
            var weekOne = (Border)lookahead.FindName("WeekOnePanel");
            var weekTwo = (Border)lookahead.FindName("WeekTwoPanel");
            var weekThree = (Border)lookahead.FindName("WeekThreePanel");
            var rollingScroll = (ScrollViewer)lookahead.FindName("RollingPageScroll");
            var weekOneScroll = (ScrollViewer)lookahead.FindName("WeekOneScrollViewer");
            var weekOneTasks = (ItemsControl)lookahead.FindName("WeekOneTaskList");
            check(rollingScroll.ExtentWidth <= rollingScroll.ViewportWidth + .5,
                $"UX-1.3 lookahead has no horizontal overflow at {size.Item1}x{size.Item2} / {scale:0.##}");
            check(weekOneScroll.ActualHeight > 100 && weekOneScroll.ViewportHeight > 80 && weekOneTasks.Items.Count == 3 && weekOneTasks.ActualHeight > 0,
                $"UX-1.3 Week 1 task boards render in their lane at {size.Item1}x{size.Item2} / {scale:0.##} (view={lookahead.ActualWidth:0},grid={weeks.ActualWidth:0}x{weeks.ActualHeight:0},rows={string.Join(',',weeks.RowDefinitions.Select(r=>$"{r.ActualHeight:0}"))},lane={weekOne.ActualHeight:0},scroll={weekOneScroll.ActualHeight:0},viewport={weekOneScroll.ViewportHeight:0},items={weekOneTasks.Items.Count},itemsHeight={weekOneTasks.ActualHeight:0})");
            if (lookahead.ActualWidth < 900)
            {
                check(weekOne.ActualWidth > 0 && weekTwo.ActualWidth > 0 && weekThree.ActualWidth > 0 &&
                      Grid.GetRow(weekOne) == 0 && Grid.GetRow(weekTwo) == 1 && Grid.GetRow(weekThree) == 2 &&
                      Math.Abs(weekOne.ActualWidth - weekThree.ActualWidth) < 2,
                    $"UX-1.3 narrow lookahead stacks all three week lanes accessibly at {size.Item1}x{size.Item2} / {scale:0.##}");
            }
            else
            {
                double width = weeks.ActualWidth;
                check(Grid.GetRow(weekOne) == 0 && Grid.GetRow(weekTwo) == 0 && Grid.GetRow(weekThree) == 0 &&
                      Math.Abs(weekOne.ActualWidth / width - .40) < .025 &&
                      Math.Abs(weekTwo.ActualWidth / width - .32) < .025 &&
                      Math.Abs(weekThree.ActualWidth / width - .28) < .025,
                    $"UX-1.3 wide lookahead preserves 40/32/28 work-area proportions at {size.Item1}x{size.Item2} / {scale:0.##}");
            }
        }

        check(shell.RollingPlan.AllTasks.Count == 10 && shell.RollingPlan.AllTasks.Select(t => t.Id).Distinct().Count() == 10,
            "UX-1.3 visual changes preserve ten unique rolling Mock task identities");
        check(shell.Schedule.AllRows.Count > 0 && shell.Schedule.Relations.Count == 13,
            "UX-1.3 visual changes preserve the existing schedule task and relation sources");
        check(shell.Dashboard.Data?.Reliability.ToString() == "Mock",
            "UX-1.3 visual changes preserve dashboard Mock source reliability");
    }
}
