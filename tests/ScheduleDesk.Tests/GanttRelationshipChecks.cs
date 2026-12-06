using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Schedule;
using ScheduleDesk.Domain;

internal static class GanttRelationshipChecks
{
    public static void Run(MainWindow window, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        var vm=window.ViewModel.Schedule;
        var inspectorWasExpanded=vm.Inspector.IsExpanded;
        vm.Inspector.IsExpanded=false; pump();
        var reader=new MockScheduleReader();
        var relations=reader.ReadRelations(window.ViewModel.Project.Id);
        var rows=vm.AllRows;
        var data=rows.Select(row=>row.Task).ToArray();
        var timeline=GanttTimeline.Create(rows);
        var fullViewport=new GanttRelationViewport(-24,0,timeline.ContentWidth+48,rows.Count*46);
        check(relations.Count==13 && ReferenceEquals(relations,vm.Relations) && relations.All(relation=>rows.Any(row=>row.TaskId==relation.PredecessorId) && rows.Any(row=>row.TaskId==relation.SuccessorId)),"UI-03B-3 single Mock reader supplies task-linked stable relationship identities");
        check(relations.Select(relation=>relation.Kind).Distinct().Count()==4 && relations.Any(relation=>relation.LagDays>0) && relations.Any(relation=>relation.LagDays<0),"UI-03B-3 Mock data covers FS/SS/FF/SF and signed Lag");
        var all=GanttRelationshipLayout.Build(rows,relations,timeline,GanttRelationshipMode.VisibleRange,null,fullViewport);
        check(all.Routes.Count==relations.Count && all.Omitted.Count==0,"UI-03B-3 full display projection retains every CPM relation");
        foreach(var kind in Enum.GetValues<ScheduleRelationKind>())
        {
            var route=all.Routes.First(item=>item.Relation.Kind==kind);
            var sourceFinish=kind is ScheduleRelationKind.FinishToStart or ScheduleRelationKind.FinishToFinish;
            var targetFinish=kind is ScheduleRelationKind.FinishToFinish or ScheduleRelationKind.StartToFinish;
            var sourceIndex=rows.ToList().IndexOf(route.Predecessor);var targetIndex=rows.ToList().IndexOf(route.Successor);
            var expectedSource=GanttRelationshipLayout.Endpoint(route.Predecessor,sourceIndex,sourceFinish,timeline);
            var expectedTarget=GanttRelationshipLayout.Endpoint(route.Successor,targetIndex,targetFinish,timeline);
            check(route.Points[0]==expectedSource && route.Points[^1]==expectedTarget,$"UI-03B-3 {kind} uses the correct start/finish ports");
            check(Math.Sign(route.Points[^1].X-route.Points[^2].X)==(targetFinish?-1:1) && route.Points[^1].Y==route.Points[^2].Y,$"UI-03B-3 {kind} arrow points into the successor endpoint");
            check(route.Points.Zip(route.Points.Skip(1)).All(pair=>pair.First.X==pair.Second.X || pair.First.Y==pair.Second.Y) && route.Points.All(point=>double.IsFinite(point.X)&&double.IsFinite(point.Y)), $"UI-03B-3 {kind} route is finite and orthogonal");
            check(route.ToolTipText.Contains(route.Predecessor.Name) && route.ToolTipText.Contains(route.Successor.Name) && route.ToolTipText.Contains(route.Relation.TypeLabel) && route.ToolTipText.Contains(route.Relation.LagLabel),$"UI-03B-3 {kind} tooltip identifies both tasks, relation type, and signed Lag");
        }
        check(relations.Any(relation=>relation.LagLabel=="-2d") && relations.Any(relation=>relation.LagLabel=="+3d") && relations.Any(relation=>relation.LagLabel=="0d"),"UI-03B-3 positive/negative/zero Lag labels are explicit and read-only");
        var lagChanged=relations.Select(relation=>relation with {LagDays=relation.LagDays+100}).ToArray();
        var changedPlan=GanttRelationshipLayout.Build(rows,lagChanged,timeline,GanttRelationshipMode.VisibleRange,null,fullViewport);
        check(all.Routes.Zip(changedPlan.Routes).All(pair=>pair.First.Points.SequenceEqual(pair.Second.Points)),"UI-03B-3 Lag metadata cannot shift task endpoints or reschedule dates");
        var steel=rows.Single(row=>row.WbsCode=="1.2.2.1");
        var direct=GanttRelationshipLayout.Build(rows,relations,timeline,GanttRelationshipMode.SelectedTask,steel.TaskId,fullViewport);
        check(direct.ConsideredCount==reader.ReadDirectRelations(steel.TaskId).Count && direct.Routes.All(route=>route.Relation.PredecessorId==steel.TaskId || route.Relation.SuccessorId==steel.TaskId),"UI-03B-3 default selection mode contains only direct predecessors and successors");
        var hidden=GanttRelationshipLayout.Build(rows,relations,timeline,GanttRelationshipMode.Hidden,steel.TaskId,fullViewport);
        check(hidden.Routes.Count==0 && relations.Count==13,"UI-03B-3 hide mode removes drawings without deleting relation data");
        var coordination=relations[0] with {Scope=ScheduleRelationScope.FieldCoordination};
        var scoped=GanttRelationshipLayout.Build(rows,relations.Append(coordination).ToArray(),timeline,GanttRelationshipMode.VisibleRange,null,fullViewport);
        check(scoped.ExcludedCoordinationCount==1 && scoped.Routes.Count==relations.Count && scoped.Routes.All(route=>route.Relation.Scope==ScheduleRelationScope.CpmLogic),"UI-03B-3 future field coordination is kept separate from CPM logic display");
        var reversed=rows.Reverse().ToArray();
        var reordered=GanttRelationshipLayout.Build(reversed,relations,timeline,GanttRelationshipMode.VisibleRange,null,fullViewport);
        check(reordered.Routes.All(route=>route.Points[0].Y==Array.FindIndex(reversed,row=>row.TaskId==route.Relation.PredecessorId)*46+23 && route.Points[^1].Y==Array.FindIndex(reversed,row=>row.TaskId==route.Relation.SuccessorId)*46+23),"UI-03B-3 reordering resolves current row placement from TaskId instead of a permanent row number");
        StressProjection(window,check,pump);

        ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex=1;window.WindowState=WindowState.Maximized;pump();
        vm.SearchText="";vm.StatusFilter=null;vm.ExpandAllCommand.Execute(null);pump();
        var view=(ScheduleView)window.FindName("SchedulePage");
        var chart=(GanttChartSurface)view.FindName("GanttSurface");
        var viewport=(ScrollViewer)view.FindName("GanttScroll");
        var picker=(ComboBox)view.FindName("RelationshipModePicker");
        var grid=(DataGrid)view.FindName("TaskGrid");
        check(vm.RelationshipMode==GanttRelationshipMode.SelectedTask && picker.SelectedIndex==1,"UI-03B-3 selected-task direct relations are the default MVVM display mode");
        vm.SelectTask(steel.TaskId);pump();
        picker.SelectedIndex=0;pump();
        check(chart.RelationshipMode==GanttRelationshipMode.Hidden && chart.RelationshipPlan.Routes.Count==0 && ReferenceEquals(chart.Relationships,relations),"UI-03B-3 hide selector changes presentation while retaining the shared Mock collection");
        picker.SelectedIndex=2;Click((Button)view.FindName("GanttFitProject"));viewport.ScrollToVerticalOffset(230);pump();pump();
        check(vm.RelationshipMode==GanttRelationshipMode.VisibleRange && chart.RelationshipPlan.Routes.Count>0 && chart.RelationshipPlan.Omitted.Count>0,"UI-03B-3 visible-range mode draws viewport relations and reports offscreen associations");
        ValidatePlan("initial viewport");
        var plan=chart.RelationshipPlan;
        var hoverPoint=plan.Routes.SelectMany(route=>route.Points.Zip(route.Points.Skip(1))).Where(pair=>pair.First.Y==pair.Second.Y && Math.Abs(pair.First.X-pair.Second.X)>12 && Math.Abs(pair.First.Y%46-23)>15).Select(pair=>new Point((pair.First.X+pair.Second.X)/2,pair.First.Y)).First();
        var hover=chart.ToolTipTextAt(hoverPoint);
        check(chart.RelationshipAt(hoverPoint) is not null && hover is not null && hover.Contains("紧前") && hover.Contains("紧后") && hover.Contains("Lag"),"UI-03B-3 a relationship gutter supplies a task/type/Lag hover tooltip");
        var selected=vm.SelectedTaskId;
        check(!chart.InvokeTaskAt(hoverPoint) && vm.SelectedTaskId==selected,"UI-03B-3 relation lines do not consume task selection or select blank rows");
        var steelPoint=new Point(chart.Timeline!.XFor(steel.PlannedStart)+10,vm.VisibleRows.IndexOf(steel)*46+23);
        chart.InvokeTaskAt(steelPoint);pump();
        check(ReferenceEquals(grid.SelectedItem,steel) && chart.ToolTipTextAt(steelPoint)!.Contains(steel.Name),"UI-03B-3 task hit testing and task tooltips retain priority over relation drawings");
        var cached=chart.RelationshipPlan;chart.InvalidateVisual();pump();pump();
        check(ReferenceEquals(cached,chart.RelationshipPlan) && VisualTreeHelper.GetChildrenCount(chart)==0,"UI-03B-3 stable redraw reuses route geometry without creating per-line UI controls");
        viewport.ScrollToVerticalOffset(276);pump();pump();ValidatePlan("vertical scroll");
        check(!ReferenceEquals(cached,chart.RelationshipPlan),"UI-03B-3 viewport movement invalidates the relation geometry cache");
        foreach(var preset in Enum.GetValues<GanttTimePreset>())
        {
            Click((Button)view.FindName("Scale"+preset+"Button"));pump();viewport.ScrollToHorizontalOffset(Math.Min(90,viewport.ScrollableWidth));pump();pump();ValidatePlan(preset+" zoom and horizontal scroll");
        }
        vm.SearchText="楼承板";pump();
        check(chart.RelationshipPlan.Routes.Count==0 && chart.RelationshipPlan.Omitted.Count==relations.Count && vm.SelectedTaskId==steel.TaskId && grid.SelectedItem is null,"UI-03B-3 filtered-out endpoints are omitted without substituting ancestor or reused rows");
        check(chart.RelationshipDetailsText.Contains("未显示") && chart.RelationshipDetailsText.Contains("现场执行协同关系未接入"),"UI-03B-3 hidden associations and relation scope are explained by the status tooltip");
        vm.SearchText="";vm.CollapseAllCommand.Execute(null);pump();
        check(chart.RelationshipPlan.Routes.Count==0 && vm.Relations.Count==13,"UI-03B-3 collapsing the WBS never connects hidden endpoints to the root summary");
        vm.ExpandAllCommand.Execute(null);vm.StatusFilter=ScheduleTaskStatus.AtRisk;pump();ValidatePlan("status filter");
        vm.StatusFilter=null;vm.ExpandAllCommand.Execute(null);picker.SelectedIndex=1;vm.SelectTask(steel.TaskId);Click((Button)view.FindName("GanttFitProject"));viewport.ScrollToVerticalOffset(230);pump();pump();
        check(chart.RelationshipPlan.Routes.All(route=>route.Relation.PredecessorId==steel.TaskId || route.Relation.SuccessorId==steel.TaskId),"UI-03B-3 selected mode remains strictly direct after filtering and expansion");
        var splitter=(GridSplitter)view.FindName("WbsSplitter");
        splitter.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        splitter.RaiseEvent(new DragDeltaEventArgs(25,0){RoutedEvent=Thumb.DragDeltaEvent});
        splitter.RaiseEvent(new DragCompletedEventArgs(25,0,false){RoutedEvent=Thumb.DragCompletedEvent});pump();pump();ValidatePlan("GridSplitter resize");
        var frozen=chart.RelationshipPlan;for(var i=0;i<5;i++){pump();}
        check(ReferenceEquals(frozen,chart.RelationshipPlan),"UI-03B-3 stable layout does not invalidate itself or trigger infinite route rebuilding");
        check(rows.Select(row=>row.Task).SequenceEqual(data) && ReferenceEquals(relations,vm.Relations),"UI-03B-3 display modes and geometry preserve all Mock dates, progress values, and relationship data");
        picker.SelectedIndex=2;Click((Button)view.FindName("GanttFitProject"));viewport.ScrollToLeftEnd();viewport.ScrollToVerticalOffset(230);pump();pump();ValidatePlan("delivery viewport");
        check(chart.RelationshipPlan.Routes.Select(route=>route.Relation.Kind).Distinct().Count()==4,"UI-03B-3 delivery viewport displays all four relation types");
        capture(window,Path.Combine(output,"ui03b3-maximized.png"));
        vm.Inspector.IsExpanded=inspectorWasExpanded; pump();

        void ValidatePlan(string action)
        {
            var current=chart.RelationshipPlan;
            var bounds=new GanttRelationViewport(viewport.HorizontalOffset,viewport.VerticalOffset,viewport.ViewportWidth,viewport.ViewportHeight);
            check(current.Routes.All(route=>ReferenceEquals(route.Predecessor,vm.VisibleRows.Single(row=>row.TaskId==route.Relation.PredecessorId)) && ReferenceEquals(route.Successor,vm.VisibleRows.Single(row=>row.TaskId==route.Relation.SuccessorId)) && bounds.Contains(route.Points[0]) && bounds.Contains(route.Points[^1]) && route.Points[0].Y==vm.VisibleRows.IndexOf(route.Predecessor)*46+23 && route.Points[^1].Y==vm.VisibleRows.IndexOf(route.Successor)*46+23),$"UI-03B-3 {action}: TaskIds and visible endpoint coordinates remain aligned");
        }
    }

    private static void StressProjection(Window owner, Action<bool,string> check, Action pump)
    {
        var rows=Enumerable.Range(0,1000).Select(i=>new ScheduleTaskRowViewModel(new ScheduleTask(new TaskId(Guid.Parse($"f1000000-0000-4000-8000-{i+1:000000000000}")),null,$"P{i}",$"性能核查 {i}",5,new DateOnly(2027,1,1).AddDays(i%100),new DateOnly(2027,1,1).AddDays(i%100+4),0,ScheduleTaskStatus.NotStarted,ScheduleTaskKind.CpmActivity,"测试夹具"),0)).ToArray();
        var relations=Enumerable.Range(0,1000).SelectMany(i=>Enumerable.Range(1,5).Select(j=>new ScheduleRelation(rows[i].TaskId,rows[(i+j)%1000].TaskId,(ScheduleRelationKind)(j%4),j-3))).ToArray();
        var timer=Stopwatch.StartNew();GanttRelationPlan? plan=null;
        for(var i=0;i<30;i++)plan=GanttRelationshipLayout.Build(rows,relations,GanttTimeline.Create(rows),GanttRelationshipMode.VisibleRange,null,new(0,400*46,1000,12*46));
        timer.Stop();
        Console.WriteLine($"UI-03B-3 PERF: 1000 tasks / {relations.Length} relations / 30 viewport projections: {timer.Elapsed.TotalMilliseconds:F1} ms; rendered routes={plan!.Routes.Count}");
        check(timer.Elapsed.TotalSeconds<2 && plan!.Routes.Count>0 && plan.Routes.Count<=60 && plan.Omitted.Count>4900,"UI-03B-3 5000-relation projection culls offscreen endpoints with bounded viewport geometry");
        var chart=new GanttChartSurface {ShowAxis=false,Rows=new System.Collections.ObjectModel.ObservableCollection<ScheduleTaskRowViewModel>(rows),RangeRows=rows,Relationships=relations,RelationshipMode=GanttRelationshipMode.VisibleRange};
        var viewport=new ScrollViewer {Content=chart,CanContentScroll=false,HorizontalScrollBarVisibility=ScrollBarVisibility.Visible,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        viewport.ScrollChanged+=(_,_)=>chart.SetRelationshipViewport(new Rect(viewport.HorizontalOffset,viewport.VerticalOffset,viewport.ViewportWidth,viewport.ViewportHeight));
        var testWindow=new Window {Owner=owner,Title="UI-03B-3 自动压力核查 / 测试夹具",ShowInTaskbar=false,Width=700,Height=500,Content=viewport};
        try
        {
            testWindow.Show();pump();viewport.ScrollToVerticalOffset(400*46);pump();
            timer.Restart();
            for(var i=0;i<20;i++) {viewport.ScrollToVerticalOffset((400+i)*46+11);chart.ZoomBy(viewport,i%2==0?1.05:1/1.05);pump();pump();}
            timer.Stop();
            var cached=chart.RelationshipPlan;pump();pump();
            Console.WriteLine($"UI-03B-3 NATIVE PERF: 1000 tasks / 5000 relations / 20 scroll+zoom frames: {timer.Elapsed.TotalMilliseconds:F1} ms; rendered routes={cached.Routes.Count}");
            check(timer.Elapsed.TotalSeconds<3 && cached.Routes.Count>0 && cached.Routes.Count<=60 && ReferenceEquals(cached,chart.RelationshipPlan),"UI-03B-3 native WPF stress viewport scrolls and zooms without unbounded redraw or per-line controls");
        }
        finally {testWindow.Close();owner.Activate();pump();}
    }
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
}
