using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Dashboard;
using ScheduleDesk.Domain;
internal static class DashboardChecks {
    private sealed class Reader(MockDashboardData data):IProjectDashboardReader {public MockDashboardData Read(ProjectContext project)=>data;}
    public static void Run(MainWindow window,string output,Action<bool,string> check,Action pump,Action<Window,string> capture) {
        var shell=window.ViewModel;var vm=shell.Dashboard;var data=vm.Data!;
        check(vm.IsAvailable && data.Reliability==Reliability.Mock,"UI02 explicitly Mock and valid");
        check(Math.Abs(data.Disciplines.Sum(x=>x.Weight)-1)<.000001,"UI02 weights total 100%");
        check(Math.Abs(data.ActualPercent-68.5)<.000001 && Math.Abs(data.ActualPercent-data.Disciplines.Sum(x=>x.Weight*x.Actual))<.000001,"UI02 weighted KPI from discipline contributions");
        check(Math.Abs(data.ActualPercent-data.Disciplines.Average(x=>x.Actual))>1,"UI02 no arithmetic averaging");
        check(data.PlannedPercent==72 && data.Deviation==-3.5,"UI02 plan and deviation source");
        check(data.Trend.Where(t=>t.Actual.HasValue).Max(t=>t.Date)==data.DataDate && data.Trend.All(t=>t.Date<=data.DataDate || t.Actual==null),"UI02 actual curve stops at Data Date");
        check(data.Trend.Single(t=>t.Date==data.DataDate).Forecast==data.ActualPercent,"UI02 forecast anchor matches actual cutoff");
        check(Enum.GetValues<RiskLevel>().Sum(l=>data.Risks.Count(x=>x.Level==l))==data.Risks.Count && data.HighRiskCount==2,"UI02 risk count matches list");
        check(data.Decisions.All(x=>data.Risks.Any(r=>r.Id==x.RelatedRiskId)),"UI02 decisions linked to risk list");
        check(data.Milestones.All(x=>x.DeviationDays==x.Forecast.DayNumber-x.Planned.DayNumber),"UI02 milestone date difference");
        check(Math.Abs(data.Ppc-100d*48/58)<.000001 && data.Decisions.Count==3,"UI02 PPC and decision KPI source");
        var badModels=new[]{
            data with{Disciplines=[new("坏权重",.5,20)]},
            data with{Disciplines=[new("非数值",1,double.NaN)]},
            data with{Trend=data.Trend.Select((x,i)=>i==data.Trend.Count-1?x with{Actual=90}:x).ToArray()},
            data with{Trend=data.Trend.Reverse().ToArray()},
            data with{Trend=data.Trend.Select(x=>x.Date==data.DataDate?x with{Actual=40}:x).ToArray()},
            data with{WeeklyCompleted=59},
            data with{ProjectId=Guid.Empty},
            data with{Decisions=[new("无关联","—","—","bad")]},
            data with{Risks=[new("R1","无效等级",(RiskLevel)100,"","")]},
            data with{RemainingDays=-1}
        };
        foreach(var bad in badModels){var guarded=new DashboardViewModel(new Reader(bad),shell.Project);check(!guarded.IsAvailable && guarded.Error.StartsWith("演示数据不可用"),"UI02 abnormal Mock blocked");}
        void Invoke(Button button) {var peer=new ButtonAutomationPeer(button);((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();pump();}
        var page=(DashboardView)window.FindName("DashboardPage");var dialog=(ExpandedChartDialog)window.FindName("ChartDialog");
        var emptyRisk=new DashboardViewModel(new Reader(data with{Risks=[],Decisions=[]}),shell.Project);
        check(emptyRisk.IsAvailable,"UI02 empty risk list is a valid zero-risk demonstration");
        var emptyChart=new RiskOverviewView{Model=emptyRisk,Width=300,Height=100};emptyChart.Measure(new(300,100));emptyChart.Arrange(new(0,0,300,100));
        var emptyImage=new System.Windows.Media.Imaging.RenderTargetBitmap(300,100,96,96,PixelFormats.Pbgra32);emptyImage.Render(emptyChart);
        check(true,"UI02 zero-risk chart renders without Max-on-empty exception");
        var nav=(ListBox)window.FindName("WorkspaceNav");var zoom=(ComboBox)window.FindName("ZoomPicker");var scroll=(ScrollViewer)window.FindName("PageScroll");
        var names=new[]{"ExpandProgress","ExpandDiscipline","ExpandRisk"};
        foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)}) {
            var dpi=VisualTreeHelper.GetDpi(window);window.Width=size.Item1/dpi.DpiScaleX;window.Height=size.Item2/dpi.DpiScaleY;
            foreach(var scale in new[]{1.0,.8,1.25}) {
                zoom.SelectedIndex=scale==.8?0:scale==1?1:2;nav.SelectedIndex=0;scroll.ScrollToTop();pump();
                check(page.IsVisible,"UI02 dashboard inserted into existing shell");
                check(scroll.ExtentWidth<=scroll.ViewportWidth+.5,"UI02 no horizontal scroll "+size+" scale "+scale);
                foreach(var name in new[]{"Hero","TrendPanel","SideCharts","MilestonePanel","DecisionPanel"}) {
                    var element=(FrameworkElement)page.FindName(name);var rect=element.TransformToAncestor(scroll).TransformBounds(new Rect(element.RenderSize));
                    check(rect.Left>=-.5 && rect.Right<=scroll.ActualWidth+.5,"UI02 dashboard horizontal bounds "+name);
                }
                capture(window,System.IO.Path.Combine(output,$"dashboard-{size.Item1}x{size.Item2}-zoom{scale*100:0}.png"));
                for(int i=0;i<3;i++) {
                    var source=(Button)page.FindName(names[i]);source.BringIntoView();source.Focus();pump();
                    var before=shell.Selection;
                    bool plan=vm.ShowPlan,actual=vm.ShowActual,forecast=vm.ShowForecast;
                    Invoke(source);
                    check(vm.IsExpanded && dialog.IsVisible && vm.ChartKind==(DashboardChartKind)i,"UI02 expanded chart opens "+i);
                    check(!nav.IsEnabled && !scroll.IsEnabled,"UI02 modal prevents background interaction");
                    check(Keyboard.FocusedElement==dialog.FindName("CloseButton"),"UI02 modal receives initial focus");
                    var expanded=(FrameworkElement)dialog.FindName(i==0?"ExpandedProgress":i==1?"ExpandedDiscipline":"ExpandedRisk");
                    check(expanded.IsVisible && expanded.ActualHeight>=220,"UI02 larger native chart rendered");
                    expanded.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});
                    check(expanded.ToolTip is string tooltip && tooltip.Contains("Mock") && (tooltip.Contains("%") || tooltip.Contains("项")),"UI02 hover reads numeric Mock tooltip");
                    var filter=(ComboBox)dialog.FindName("FilterPicker");
                    filter.SelectedIndex=1;pump();
                    check(vm.Filter==vm.Filters[1] && vm.RelatedItems.Count>0,"UI02 filter updates related list");
                    if(i==0)check(vm.RelatedItems.All(x=>DateOnly.ParseExact(x[..10],"yyyy-MM-dd")>=data.DataDate),"UI02 trend date filter");
                    if(i==1)check(vm.RelatedItems.Count==1 && vm.RelatedItems[0].Contains("土建工程"),"UI02 discipline filter");
                    if(i==2)check(vm.RelatedItems.Count==data.HighRiskCount && vm.RelatedItems.All(x=>x.Contains("高风险")),"UI02 risk filter matches source");
                    if(size==(1600,900) && scale==1) {
                        filter.SelectedIndex=0;pump();
                        capture(window,System.IO.Path.Combine(output,$"expanded-{i}-1600x900.png"));
                    }
                    if(i==0) {
                        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                        window.RaiseEvent(args);pump();check(args.Handled,"UI02 Escape routed key handled");
                    } else if(i==1)Invoke((Button)dialog.FindName("CloseButton"));
                    else {
                        var backdrop=(Grid)dialog.FindName("Backdrop");
                        backdrop.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseDownEvent});pump();
                    }
                    check(!vm.IsExpanded && dialog.Visibility==Visibility.Collapsed && nav.IsEnabled,"UI02 close restores shell");
                    check(Keyboard.FocusedElement==source,"UI02 focus returns to chart launcher");
                    check(shell.Selection==before && ReferenceEquals(vm.Data,data),"UI02 no project or source mutation");
                    check(vm.Filter=="全部" && vm.ShowPlan==plan && vm.ShowActual==actual && vm.ShowForecast==forecast,"UI02 view state restores on close");
                }
            }
        }
        foreach(var name in new[]{"PlanLegend","ActualLegend","ForecastLegend"}) {
            var box=(CheckBox)page.FindName(name);var peer=new CheckBoxAutomationPeer(box);((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();pump();
        }
        check(!vm.ShowPlan && !vm.ShowActual && !vm.ShowForecast,"UI02 independent legend visibility");
        vm.ShowPlan=true;vm.ShowActual=true;vm.ShowForecast=true;pump();
        foreach(var key in new[]{"schedule","lookahead"}) {
            var button=(Button)page.FindName(key=="schedule"?"ViewScheduleLink":"ViewLookaheadLink");Invoke(button);
            check(!page.IsVisible && shell.Current.Key==key,"UI02 destination placeholder intact "+key);
            shell.Navigate(shell.Workspaces[0]);pump();
            check(page.IsVisible && ReferenceEquals(shell.Dashboard.Data,data),"UI02 returning home preserves read model");
        }
        zoom.SelectedIndex=1;nav.SelectedIndex=0;scroll.ScrollToTop();pump();
    }
}
