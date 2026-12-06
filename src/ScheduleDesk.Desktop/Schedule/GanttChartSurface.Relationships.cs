using System.Windows;
using System.Windows.Media;
using ScheduleDesk.Application;
using ScheduleDesk.Domain;

namespace ScheduleDesk.Desktop.Schedule;

public sealed partial class GanttChartSurface
{
    public static readonly DependencyProperty RelationshipsProperty = DependencyProperty.Register(nameof(Relationships),
        typeof(IReadOnlyList<ScheduleRelation>), typeof(GanttChartSurface), new FrameworkPropertyMetadata(null, OnRelationshipLayoutChanged));
    public static readonly DependencyProperty RelationshipModeProperty = DependencyProperty.Register(nameof(RelationshipMode),
        typeof(GanttRelationshipMode), typeof(GanttChartSurface), new FrameworkPropertyMetadata(GanttRelationshipMode.SelectedTask, OnRelationshipLayoutChanged));
    public static readonly DependencyProperty SelectedTaskIdProperty = DependencyProperty.Register(nameof(SelectedTaskId),
        typeof(TaskId?), typeof(GanttChartSurface), new FrameworkPropertyMetadata(null, OnRelationshipLayoutChanged));
    private static readonly DependencyPropertyKey RelationshipStatusTextPropertyKey = DependencyProperty.RegisterReadOnly(nameof(RelationshipStatusText),
        typeof(string), typeof(GanttChartSurface), new PropertyMetadata("CPM关系 · MOCK"));
    public static readonly DependencyProperty RelationshipStatusTextProperty = RelationshipStatusTextPropertyKey.DependencyProperty;
    private static readonly DependencyPropertyKey RelationshipDetailsTextPropertyKey = DependencyProperty.RegisterReadOnly(nameof(RelationshipDetailsText),
        typeof(string), typeof(GanttChartSurface), new PropertyMetadata("现场执行协同关系未接入；Mock关系不用于计算。"));
    public static readonly DependencyProperty RelationshipDetailsTextProperty = RelationshipDetailsTextPropertyKey.DependencyProperty;

    public IReadOnlyList<ScheduleRelation> Relationships { get => (IReadOnlyList<ScheduleRelation>?)GetValue(RelationshipsProperty) ?? Array.Empty<ScheduleRelation>(); set => SetValue(RelationshipsProperty, value); }
    public GanttRelationshipMode RelationshipMode { get => (GanttRelationshipMode)GetValue(RelationshipModeProperty); set => SetValue(RelationshipModeProperty, value); }
    public TaskId? SelectedTaskId { get => (TaskId?)GetValue(SelectedTaskIdProperty); set => SetValue(SelectedTaskIdProperty, value); }
    public string RelationshipStatusText => (string)GetValue(RelationshipStatusTextProperty);
    public string RelationshipDetailsText => (string)GetValue(RelationshipDetailsTextProperty);
    public GanttRelationPlan RelationshipPlan => GetRelationshipPlan();
    private GanttRelationViewport? relationViewport;
    private GanttRelationPlan? cachedRelationPlan;
    private GanttRelationPlan? drawnRelationPlan;
    private readonly List<(Geometry Path, Geometry Arrow)> relationGeometry = [];

    public void SetRelationshipViewport(Rect viewport)
    {
        var next = new GanttRelationViewport(viewport.Left, viewport.Top, viewport.Width, viewport.Height);
        if (relationViewport == next) return;
        relationViewport = next;
        InvalidateRelationshipPlan();
    }

    private static void OnRelationshipLayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((GanttChartSurface)sender).InvalidateRelationshipPlan();

    private void InvalidateRelationshipPlan()
    {
        cachedRelationPlan = null;
        drawnRelationPlan = null;
        InvalidateVisual();
    }

    private GanttRelationPlan GetRelationshipPlan()
    {
        if (cachedRelationPlan is not null) return cachedRelationPlan;
        var timeline = Timeline;
        var rows = Rows?.ToArray() ?? Array.Empty<ScheduleTaskRowViewModel>();
        var viewport = relationViewport ?? new(0, 0, ActualWidth, ActualHeight);
        var plan = timeline is null || AxisOnly ? new GanttRelationPlan([], [], 0, 0) :
            GanttRelationshipLayout.Build(rows, Relationships, timeline, RelationshipMode, SelectedTaskId, viewport, BodyTop);
        cachedRelationPlan = plan;
        var status = RelationshipMode == GanttRelationshipMode.Hidden ? $"CPM · MOCK 已隐藏（{Relationships.Count(relation => relation.Scope == ScheduleRelationScope.CpmLogic)}）" :
            RelationshipMode == GanttRelationshipMode.SelectedTask && SelectedTaskId is null ? "请选择任务查看直接关系" :
            $"CPM · MOCK 显示 {plan.Routes.Count}/{plan.ConsideredCount} · 未显示关联 {plan.Omitted.Count}";
        if (RelationshipStatusText != status) SetValue(RelationshipStatusTextPropertyKey, status);
        var tasks = (RangeRows ?? rows).ToDictionary(row => row.TaskId);
        string Name(TaskId id) => tasks.TryGetValue(id, out var task) ? $"{task.WbsCode} {task.Name}" : id.Value.ToString("D");
        var details = "CPM逻辑 · Mock只读；不计算关键线路、浮时或预测。\n现场执行协同关系未接入。\n仅连接当前可见任务且两端均在视口内的关系；折叠、筛选或滚出视口的关系不画替代连线。";
        foreach (var relation in plan.Omitted.Take(10)) details += $"\n未显示：{Name(relation.PredecessorId)} → {Name(relation.SuccessorId)} · {relation.TypeLabel} {relation.LagLabel}";
        if (plan.Omitted.Count > 10) details += $"\n另有 {plan.Omitted.Count - 10} 条未显示关系。";
        if (RelationshipDetailsText != details) SetValue(RelationshipDetailsTextPropertyKey, details);
        return plan;
    }

    private void DrawRelationships(DrawingContext dc)
    {
        var plan = GetRelationshipPlan();
        if (!ReferenceEquals(drawnRelationPlan, plan))
        {
            relationGeometry.Clear();
            foreach (var route in plan.Routes)
            {
                var path = new StreamGeometry();
                using (var context = path.Open())
                {
                    context.BeginFigure(ToPoint(route.Points[0]), false, false);
                    foreach (var point in route.Points.Skip(1)) context.LineTo(ToPoint(point), true, false);
                }
                path.Freeze();
                var tip = route.Points[^1];
                var previous = route.Points[^2];
                var direction = Math.Sign(tip.X - previous.X);
                var arrow = new StreamGeometry();
                using (var context = arrow.Open())
                {
                    context.BeginFigure(ToPoint(tip), true, true);
                    context.LineTo(new(tip.X - direction * 6, tip.Y - 3), true, false);
                    context.LineTo(new(tip.X - direction * 6, tip.Y + 3), true, false);
                }
                arrow.Freeze();
                relationGeometry.Add((path, arrow));
            }
            drawnRelationPlan = plan;
        }
        var brush = ResourceBrush(RelationshipMode == GanttRelationshipMode.SelectedTask ? "GanttRelationSelected" : "GanttRelation", Color.FromRgb(105, 136, 151));
        var pen = new Pen(brush, 1.15) { LineJoin = PenLineJoin.Round };
        foreach (var (path, arrow) in relationGeometry)
        {
            dc.DrawGeometry(null, pen, path);
            dc.DrawGeometry(brush, null, arrow);
        }
    }

    public GanttRelationRoute? RelationshipAt(Point point)
    {
        foreach (var route in GetRelationshipPlan().Routes)
            for (var i = 1; i < route.Points.Count; i++)
            {
                var a = route.Points[i - 1];var b = route.Points[i];
                var dx = b.X - a.X;var dy = b.Y - a.Y;
                var lengthSquared = dx * dx + dy * dy;
                if (lengthSquared < .01) continue;
                var t = Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
                if (Math.Pow(point.X - a.X - t * dx, 2) + Math.Pow(point.Y - a.Y - t * dy, 2) <= 16) return route;
            }
        return null;
    }

    public string? ToolTipTextAt(Point point)
    {
        var row = TaskAtPointer(point, out _);
        if (row is not null && PointerHitsGlyph(row, point)) return BuildTaskToolTipText(row);
        return RelationshipAt(point)?.ToolTipText;
    }

    private static Point ToPoint(GanttPoint point) => new(point.X, point.Y);
}
