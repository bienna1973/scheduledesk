using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Forecast;
using ScheduleDesk.Domain;

internal static class ForecastIntegrationChecks
{
    private sealed class SnapshotReader(ForecastScenarioSnapshot snapshot) : IForecastScenarioReader
    {
        public ForecastScenarioSnapshot Read(ProjectContext project) => snapshot;
    }

    public static void Run(MainWindow window, Action<bool, string> check, Action pump)
    {
        var project = window.ViewModel.Project;
        var source = new MockForecastScenarioReader().Read(project);
        var fixture = Expand(source);
        var fixtureVm = new ForecastViewModel(new SnapshotReader(fixture), project);
        check(fixture.Milestones.Count == 25 && fixtureVm.Milestones.Count == 25 && fixtureVm.Milestones.Select(item => item.Id).Distinct().Count() == 25,
            "UI-05D independent fixture expands to 25 stable milestones without modifying the shared demo reader");
        check(fixture.F2Candidates!.Count == 3 && fixture.F2Candidates.All(candidate => candidate.ResourceDemands!.Count == 15 && candidate.ResourceSupplies!.Count == 15 && candidate.Constraints!.Count == 15 && candidate.Drivers!.Count == 14 && candidate.Risks!.Count == 14),
            "UI-05D independent fixture covers three candidates with 15 resource/constraint rows and 14 driver/risk links each");
        check(fixture.F2Candidates.SelectMany(candidate => candidate.Risks!).Select(risk => risk.Id).Distinct().Count() == 42 && fixture.F2Candidates.SelectMany(candidate => candidate.Risks!).All(risk => fixture.F2Candidates.Any(candidate => candidate.Id == risk.ScenarioId)),
            "UI-05D expanded risk fixture maintains unique RiskScenarioIds and valid ScenarioId ownership");
        check(fixture.F2Candidates.SelectMany(candidate => candidate.ResourceDemands!).All(demand => fixture.F2Candidates.SelectMany(candidate => candidate.ResourceSupplies!).Any(supply => supply.ScenarioId == demand.ScenarioId && supply.ResourceId == demand.ResourceId && supply.StartDate == demand.StartDate && supply.EndDate == demand.EndDate)),
            "UI-05D expanded resource fixture retains matching scenario, resource, and date-window identities");

        for (var i = 0; i < 60; i++)
        {
            var candidate = fixtureVm.Candidates[i % fixtureVm.Candidates.Count];
            check(fixtureVm.SelectScenario(candidate.Id), "UI-05D rapid F2 switching accepts valid stable ScenarioId");
            check(fixtureVm.SelectedRisks.Count == 14 && fixtureVm.SelectedRisks.All(risk => risk.ScenarioId == candidate.Id) && fixtureVm.ResourceLoads.Count == 15 && fixtureVm.SelectedDrivers.Count == 14,
                "UI-05D rapid F2 switch keeps expanded risks, resources, and drivers on the same ScenarioId");
        }
        check(!fixtureVm.SelectScenario(Guid.NewGuid()) && fixtureVm.SelectedCandidate?.Id == fixtureVm.Candidates[2].Id,
            "UI-05D expanded fixture rejects an unknown scenario without losing current selection");
        check(fixture.F2Candidates.SelectMany(candidate => candidate.Risks!).Any(risk => risk.AssumedImpactDays is null) && fixture.F2Candidates.SelectMany(candidate => candidate.Risks!).Any(risk => risk.AssumedImpactDays is not null) && fixtureVm.UncertaintyRangeLabel == "预测范围未评估",
            "UI-05D missing values remain unknown while explicitly provided risk assumptions remain labeled as assumptions");

        var originalState = window.WindowState;
        window.WindowState = WindowState.Normal;
        var dpi = VisualTreeHelper.GetDpi(window);
        var nav = (ListBox)window.FindName("WorkspaceNav");
        var zoom = (ComboBox)window.FindName("ZoomPicker");
        var page = (ForecastView)window.FindName("ForecastPage");
        var tabs = page.AnalysisTabs;
        var picker = (ComboBox)page.FindName("ScenarioPicker");
        var tabNames = new[] { "节点详情", "资源负荷", "成本比较", "施工约束", "工期驱动因素", "风险与管理决策" };
        foreach (var size in new[] { (1280, 720), (1600, 900), (1920, 1080) })
        foreach (var scale in new[] { .8, 1d, 1.25 })
        {
            window.Width = size.Item1 / dpi.DpiScaleX;
            window.Height = size.Item2 / dpi.DpiScaleY;
            zoom.SelectedIndex = scale < .9 ? 0 : scale > 1.1 ? 2 : 1;
            nav.SelectedIndex = 3;
            picker.SelectedItem = window.ViewModel.Forecast.Candidates[2];
            tabs.SelectedIndex = 5;
            pump(); page.UpdateLayout(); page.PageViewport.ScrollToEnd();
            check(page.ActualWidth > 450,
                $"UI-05D Forecast page has usable width at {size.Item1}x{size.Item2} / app zoom {scale} (page={page.ActualWidth:0.0})");
            check(page.AnalysisTabs.ActualWidth <= page.ActualWidth + .5,
                $"UI-05D analysis tabs stay within page at {size.Item1}x{size.Item2} / app zoom {scale} (tabs={page.AnalysisTabs.ActualWidth:0.0},page={page.ActualWidth:0.0})");
            check(page.RiskTable.ActualWidth <= page.AnalysisTabs.ActualWidth + .5,
                $"UI-05D risk table stays within tab at {size.Item1}x{size.Item2} / app zoom {scale} (grid={page.RiskTable.ActualWidth:0.0},tabs={page.AnalysisTabs.ActualWidth:0.0})");
            foreach (var index in Enumerable.Range(0, tabNames.Length))
            {
                tabs.SelectedIndex = index; pump(); page.UpdateLayout();
                check(tabs.SelectedItem is TabItem tab && tab.Header?.ToString() == tabNames[index] && page.IsVisible,
                    $"UI-05D rapid tab navigation remains available at {size.Item1}x{size.Item2} / app zoom {scale}: {tabNames[index]}");
            }
        }
        zoom.SelectedIndex = 1;
        window.WindowState = originalState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        nav.SelectedIndex = 3;
        pump(); page.UpdateLayout();
    }

    private static ForecastScenarioSnapshot Expand(ForecastScenarioSnapshot source)
    {
        var additionalMilestones = Enumerable.Range(1, 20).Select(index => new ForecastMilestoneSnapshot(
            new(new Guid($"b3000000-0000-4000-8000-{index:000000000000}")), null, $"9.{index:00}", $"Fixture节点{index:00}", null,
            new DateOnly(2027, 1, 1).AddDays(index), new DateOnly(2027, 1, 2).AddDays(index), new DateOnly(2027, 1, 3).AddDays(index),
            "UI-05D独立测试夹具", "测试值")).ToArray();
        var milestoneList = source.Milestones.Concat(additionalMilestones).ToArray();
        var candidates = source.F2Candidates!.Select((candidate, variant) =>
        {
            var demands = candidate.ResourceDemands!.ToList();
            var supplies = candidate.ResourceSupplies!.ToList();
            var constraints = candidate.Constraints!.ToList();
            var drivers = candidate.Drivers!.ToList();
            var risks = candidate.Risks!.ToList();
            Guid ResourceId(int index) => Guid.Parse($"e4000000-0000-4000-8000-{index:000000000000}");
            Guid DemandId(int index) => Guid.Parse($"e5000000-0000-4000-8000-{variant + 1:0000}{index:00000000}");
            Guid SupplyId(int index) => Guid.Parse($"e6000000-0000-4000-8000-{variant + 1:0000}{index:00000000}");
            Guid ConstraintId(int index) => Guid.Parse($"e7000000-0000-4000-8000-{variant + 1:0000}{index:00000000}");
            Guid DriverGuid(int index) => Guid.Parse($"e8000000-0000-4000-8000-{variant + 1:0000}{index:00000000}");
            Guid RiskId(int index) => Guid.Parse($"e9000000-0000-4000-8000-{variant + 1:0000}{index:00000000}");
            var baseDriver = candidate.Drivers!.First();
            for (var index = 1; index <= 12; index++)
            {
                var resourceId = ResourceId(index);
                var start = new DateOnly(2027, 3, 1).AddDays(index - 1);
                var end = start.AddDays(6);
                demands.Add(new(DemandId(index), candidate.Id, resourceId, $"Fixture资源{index:00}", "测试工种/区域", start, end, 4 + index, "人·周", "独立测试夹具"));
                supplies.Add(new(SupplyId(index), candidate.Id, resourceId, $"Fixture资源{index:00}", "测试工种/区域", start, end,
                    5 + index, 3 + index, index, index % 4 == 0 ? null : 6 + index, "人·周", "Fixture申报单位", "测试供给", index % 4 == 0 ? "未核验" : "Mock未核验"));
                var constraint = new ForecastConstraintSnapshot(ConstraintId(index), candidate.Id, $"Fixture条件{index:00}", index % 2 == 0 ? "工作面" : "材料准备",
                    index % 5 == 0 ? "已确认阻断" : index % 3 == 0 ? "尚未核验" : "存在风险或资源冲突", index % 5 == 0,
                    start, end, null, "Fixture未核验", "扩展规模压力数据", "独立测试夹具");
                constraints.Add(constraint);
                var driver = baseDriver with
                {
                    Id = new ForecastDriverId(DriverGuid(index)), ScenarioId = candidate.Id, Name = $"Fixture驱动{index:00}",
                    ResourceId = resourceId, ConstraintId = constraint.Id,
                    Source = "独立测试夹具；仅用于规模与身份验证"
                };
                drivers.Add(driver);
                risks.Add(new(new ForecastRiskScenarioId(RiskId(index)), candidate.Id, $"Fixture风险{index:00}", "测试因素",
                    "夹具中的条件尚待核实", $"2027-03-{start.Day:00} 至 {end:yyyy-MM-dd}", driver.TaskId, driver.MilestoneId,
                    driver.Id, constraint.Id, resourceId, constraint.Status, "夹具未核验", "测试责任方", "检查关联身份及缺失值安全行为",
                    index % 2 == 0 ? index : null, index % 2 == 0 ? "显式测试假设，不是CPM结果" : "未提供影响假设", "独立测试夹具"));
            }
            var milestoneDates = candidate.MilestoneDates.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var (milestone, index) in additionalMilestones.Select((item, index) => (item, index)))
                milestoneDates[milestone.Id] = new DateOnly(2027, 1, 4).AddDays(index + variant);
            return candidate with { ResourceDemands = demands, ResourceSupplies = supplies, Constraints = constraints, Drivers = drivers, Risks = risks, MilestoneDates = milestoneDates };
        }).ToArray();
        return source with { Milestones = milestoneList, F2Candidates = candidates };
    }

}
