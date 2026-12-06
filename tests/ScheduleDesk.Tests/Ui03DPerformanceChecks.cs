using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class Ui03DPerformanceChecks
{
    private sealed class FixtureReader : IScheduleReader, IScheduleRelationshipReader
    {
        private readonly IReadOnlyList<ScheduleTask> tasks;
        private readonly IReadOnlyList<ScheduleRelation> relations;
        public FixtureReader(int count)
        {
            tasks = CreateTasks(count);
            relations = CreateRelations(tasks);
        }
        public IReadOnlyList<ScheduleTask> ReadTasks(Guid projectId) => tasks;
        public IReadOnlyList<ScheduleRelation> ReadRelations(Guid projectId) => relations;
        public IReadOnlyList<ScheduleRelation> ReadDirectRelations(TaskId taskId) => relations.Where(relation => relation.PredecessorId == taskId || relation.SuccessorId == taskId).ToArray();
    }

    private sealed record StageMetric(string Name, double Milliseconds);
    private sealed record SizeMetric(int Tasks, int Relations, int RealizedWbsRows, double FirstShowMs,
        double SearchMs, double ExpandMs, double CollapseMs, double RelationshipProjectionMs,
        double ZoomMsMedian, double ScrollSyncMsMedian, double ScrollSyncMsP95,
        long ManagedBytesAfterGc, long PrivateBytesAfter, bool StableTaskIds, bool ScrollSyncPassed);

    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump)
    {
        ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex = 1;
        window.WindowState = WindowState.Maximized;
        window.Activate();
        pump();
        var view = (ScheduleView)window.FindName("SchedulePage");
        var originalContext = view.DataContext;
        var taskGrid = (DataGrid)view.FindName("TaskGrid");
        var ganttScroll = (ScrollViewer)view.FindName("GanttScroll");
        var gantt = (GanttChartSurface)view.FindName("GanttSurface");
        var metrics = new List<SizeMetric>();

        foreach (var count in new[] { 100, 1000, 3000 })
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var reader = new FixtureReader(count);
            var vm = new ScheduleViewModel(reader, window.ViewModel.Project.Id, new DateOnly(2026, 10, 19), _ => { });
            var stableIds = vm.AllRows.Select(row => row.TaskId).ToArray();
            var firstShow = Stopwatch.StartNew();
            view.DataContext = vm;
            view.UpdateLayout(); gantt.UpdateLayout(); pump(); pump();
            firstShow.Stop();
            var wbsScroll = FindVisualChild<ScrollViewer>(taskGrid) ?? throw new InvalidOperationException("Virtualized WBS ScrollViewer not found.");

            var searchWatch = Stopwatch.StartNew();
            vm.SearchText = vm.AllRows[^1].WbsCode;
            var searchRows = vm.VisibleRows.Count;
            vm.SearchText = string.Empty;
            searchWatch.Stop();
            var expandWatch = Stopwatch.StartNew(); vm.ExpandAllCommand.Execute(null); view.UpdateLayout(); expandWatch.Stop();
            var collapseWatch = Stopwatch.StartNew(); vm.CollapseAllCommand.Execute(null); view.UpdateLayout(); collapseWatch.Stop();
            vm.ExpandAllCommand.Execute(null);
            vm.SelectTask(vm.AllRows[^1].TaskId);
            view.UpdateLayout(); pump();

            var realized = Enumerable.Range(0, taskGrid.Items.Count)
                .Count(index => taskGrid.ItemContainerGenerator.ContainerFromIndex(index) is DataGridRow { IsVisible: true });
            var timeline = GanttTimeline.Create(vm.AllRows);
            vm.RelationshipMode = GanttRelationshipMode.VisibleRange;
            gantt.RelationshipMode = GanttRelationshipMode.VisibleRange;
            var fullView = new GanttRelationViewport(0, 0, timeline.ContentWidth + 1, vm.VisibleRows.Count * GanttChartSurface.RowHeight + GanttChartSurface.AxisHeight + 1);
            var projectionWatch = Stopwatch.StartNew();
            var plan = GanttRelationshipLayout.Build(vm.VisibleRows, vm.Relations, timeline, vm.RelationshipMode, vm.SelectedTaskId, fullView, GanttChartSurface.AxisHeight);
            projectionWatch.Stop();

            var zoomTimes = new List<double>();
            for (var i = 0; i < 8; i++)
            {
                var zoomWatch = Stopwatch.StartNew();
                gantt.ZoomBy(ganttScroll, i % 2 == 0 ? 1.05 : 1 / 1.05);
                view.UpdateLayout(); pump();
                zoomWatch.Stop(); zoomTimes.Add(zoomWatch.Elapsed.TotalMilliseconds);
            }

            var scrollTimes = new List<double>();
            var syncPassed = true;
            for (var i = 0; i < 12; i++)
            {
                var offset = wbsScroll.ScrollableHeight * i / 11d;
                var scrollWatch = Stopwatch.StartNew();
                wbsScroll.ScrollToVerticalOffset(offset);
                view.UpdateLayout(); pump();
                scrollWatch.Stop(); scrollTimes.Add(scrollWatch.Elapsed.TotalMilliseconds);
                if (Math.Abs(wbsScroll.VerticalOffset - ganttScroll.VerticalOffset) > 1.5) syncPassed = false;
            }

            vm.SearchText = "NO-PERFORMANCE-MATCH";
            var noneVisible = vm.VisibleRows.Count == 0;
            vm.SearchText = string.Empty;
            vm.StatusFilter = ScheduleTaskStatus.AtRisk;
            var filteredRows = vm.VisibleRows.Select(row => row.TaskId).ToHashSet();
            var filterIdentityMatches = vm.VisibleRows.Any(row => row.Status == ScheduleTaskStatus.AtRisk) && filteredRows.Count == vm.VisibleRows.Count;
            vm.StatusFilter = null;
            var idSequenceStable = stableIds.SequenceEqual(vm.AllRows.Select(row => row.TaskId));
            vm.SelectTask(stableIds[^1]);
            var recoveredSelected = vm.SelectedTaskId == stableIds[^1] && vm.Inspector.SelectedTaskId == stableIds[^1];
            var managedBytes = GC.GetTotalMemory(true);
            var privateBytes = Process.GetCurrentProcess().PrivateMemorySize64;
            var scrollSorted = scrollTimes.Order().ToArray();
            var result = new SizeMetric(count, vm.Relations.Count, realized, firstShow.Elapsed.TotalMilliseconds,
                searchWatch.Elapsed.TotalMilliseconds, expandWatch.Elapsed.TotalMilliseconds, collapseWatch.Elapsed.TotalMilliseconds,
                projectionWatch.Elapsed.TotalMilliseconds, Median(zoomTimes), Median(scrollTimes), Percentile95(scrollSorted),
                managedBytes, privateBytes, idSequenceStable, syncPassed);
            metrics.Add(result);

            check(vm.AllRows.Count == count && vm.VisibleRows.Count == count && noneVisible && filterIdentityMatches && recoveredSelected,
                $"UI-03D {count}: independent WBS fixture search/filter/selection identity is correct ({searchRows} matching path rows)");
            check(realized <= Math.Min(count, 36) && taskGrid.EnableRowVirtualization && taskGrid.EnableColumnVirtualization,
                $"UI-03D {count}: WBS realizes only viewport rows (realized {realized}/{count}) with recycling virtualization enabled");
            check(plan.ConsideredCount == vm.Relations.Count && plan.Routes.Count + plan.Omitted.Count == vm.Relations.Count && idSequenceStable,
                $"UI-03D {count}: relation projection uses exact TaskIds and accounts for all {vm.Relations.Count} dependency edges");
            check(syncPassed, $"UI-03D {count}: WBS/Gantt vertical scroll offsets remain synchronized in 12 samples");
            Console.WriteLine("PERF " + JsonSerializer.Serialize(result));
        }

        view.DataContext = originalContext;
        view.UpdateLayout(); pump();
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "perf-results.json"), JsonSerializer.Serialize(new
        {
            CapturedAt = DateTimeOffset.Now,
            OperatingSystem = Environment.OSVersion.ToString(),
            Runtime = Environment.Version.ToString(),
            ProcessArchitecture = Environment.Is64BitProcess ? "x64" : "x86",
            DpiX = VisualTreeHelper.GetDpi(window).PixelsPerInchX,
            DpiY = VisualTreeHelper.GetDpi(window).PixelsPerInchY,
            WindowState = window.WindowState.ToString(),
            MainWindowSizeDip = new { window.ActualWidth, window.ActualHeight },
            AppScaleValuesExercisedByUiMatrix = new[] { 0.8, 1.0, 1.25 },
            Metrics = metrics
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static IReadOnlyList<ScheduleTask> CreateTasks(int count)
    {
        var start = new DateOnly(2026, 10, 19);
        var approximateGroups = Math.Max(1, (count - 1) / 101 + 1);
        var activityCount = Math.Max(0, count - 1 - approximateGroups);
        var end = start.AddDays(Math.Max(1, activityCount + 3));
        var result = new List<ScheduleTask>(count);
        var rootId = Id(1);
        result.Add(new(rootId, null, "1", "规模测试项目汇总", Math.Max(1, end.DayNumber - start.DayNumber), start, end, 0,
            ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "独立性能夹具；非产品Mock演示数据。"));
        var remaining = count - 1;
        var taskIndex = 2;
        var activityIndex = 0;
        var groupIndex = 1;
        while (remaining > 0)
        {
            var groupId = Id(taskIndex++);
            var groupLeaves = Math.Min(100, Math.Max(0, remaining - 1));
            var groupStart = start;
            var groupFinish = start.AddDays(Math.Max(1, activityIndex + groupLeaves + 2));
            result.Add(new(groupId, rootId, $"1.{groupIndex}", $"工作分区 {groupIndex:000}", Math.Max(1, groupFinish.DayNumber - groupStart.DayNumber), groupStart, groupFinish, 0,
                ScheduleTaskStatus.InProgress, ScheduleTaskKind.Summary, "独立性能夹具摘要任务。"));
            remaining--;
            for (var child = 1; child <= groupLeaves && remaining > 0; child++)
            {
                var id = Id(taskIndex++);
                var date = start.AddDays(activityIndex);
                var finish = date.AddDays(2);
                var kind = activityIndex > 0 && activityIndex % 41 == 0 ? ScheduleTaskKind.Milestone : ScheduleTaskKind.CpmActivity;
                var status = (ScheduleTaskStatus)(activityIndex % 4);
                result.Add(new(id, groupId, $"1.{groupIndex}.{child}", $"性能任务 {activityIndex + 1:0000} 长名称用于检查WBS截断", kind == ScheduleTaskKind.Milestone ? 0 : 3,
                    date, finish, activityIndex % 101, status, kind, activityIndex % 17 == 0 ? string.Empty : "独立生成的UI-03D性能夹具任务说明。"));
                activityIndex++;
                remaining--;
            }
            groupIndex++;
        }
        // Any intentionally unfilled reserved group count would not represent WBS tasks; assert the fixture itself.
        if (result.Count != count || result.Select(task => task.Id).Distinct().Count() != count)
            throw new InvalidOperationException($"Generated fixture expected {count} unique TaskIds but found {result.Count}.");
        return result;
    }

    private static IReadOnlyList<ScheduleRelation> CreateRelations(IReadOnlyList<ScheduleTask> tasks)
    {
        var activities = tasks.Where(task => task.Kind is ScheduleTaskKind.CpmActivity or ScheduleTaskKind.Milestone).ToArray();
        var relations = new List<ScheduleRelation>(Math.Max(0, activities.Length - 1));
        for (var index = 1; index < activities.Length; index++)
            relations.Add(new(activities[index - 1].Id, activities[index].Id,
                (ScheduleRelationKind)(index % 4), index % 3 == 0 ? -1 : index % 3 == 1 ? 0 : 2));
        return relations;
    }

    private static TaskId Id(int number) => new(Guid.Parse($"b3000000-0000-4000-8000-{number:X12}"));
    private static double Median(IReadOnlyList<double> values)
    {
        var ordered = values.Order().ToArray();
        return ordered.Length % 2 == 0 ? (ordered[ordered.Length / 2 - 1] + ordered[ordered.Length / 2]) / 2 : ordered[ordered.Length / 2];
    }
    private static double Percentile95(IReadOnlyList<double> sorted) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * .95) - 1)];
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
}
