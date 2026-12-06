using ScheduleDesk.Domain;

namespace ScheduleDesk.Application;

public enum GanttRelationshipMode { Hidden, SelectedTask, VisibleRange }
public readonly record struct GanttPoint(double X, double Y);
public readonly record struct GanttRelationViewport(double Left, double Top, double Width, double Height)
{
    public bool Contains(GanttPoint point) => point.X >= Left && point.X <= Left + Width && point.Y >= Top && point.Y <= Top + Height;
}

public sealed record GanttRelationRoute(ScheduleRelation Relation, ScheduleTaskRowViewModel Predecessor,
    ScheduleTaskRowViewModel Successor, IReadOnlyList<GanttPoint> Points)
{
    public string ToolTipText => $"CPM逻辑 · MOCK / 只读\n紧前：{Predecessor.WbsCode}  {Predecessor.Name}\n紧后：{Successor.WbsCode}  {Successor.Name}\n关系：{Relation.TypeLabel}    Lag：{Relation.LagLabel}\n仅显示关系，不计算关键线路、浮时或预测日期。";
}

public sealed record GanttRelationPlan(IReadOnlyList<GanttRelationRoute> Routes, IReadOnlyList<ScheduleRelation> Omitted,
    int ConsideredCount, int ExcludedCoordinationCount);

/// <summary>Pure display geometry. Lag is metadata and never shifts a task or recomputes a schedule.</summary>
public static class GanttRelationshipLayout
{
    public static GanttRelationPlan Build(IReadOnlyList<ScheduleTaskRowViewModel> visibleRows,
        IReadOnlyList<ScheduleRelation> relations, GanttTimeline timeline, GanttRelationshipMode mode,
        TaskId? selectedTaskId, GanttRelationViewport viewport, double bodyTop = 0)
    {
        var routes = new List<GanttRelationRoute>();
        var omitted = new List<ScheduleRelation>();
        var excluded = relations.Count(relation => relation.Scope != ScheduleRelationScope.CpmLogic);
        if (mode == GanttRelationshipMode.Hidden) return new(routes, omitted, 0, excluded);
        var rows = visibleRows.Select((row, index) => (row, index)).ToDictionary(item => item.row.TaskId);
        var considered = 0;
        foreach (var relation in relations)
        {
            if (relation.Scope != ScheduleRelationScope.CpmLogic) continue;
            if (mode == GanttRelationshipMode.SelectedTask && relation.PredecessorId != selectedTaskId && relation.SuccessorId != selectedTaskId) continue;
            considered++;
            if (!rows.TryGetValue(relation.PredecessorId, out var predecessor) || !rows.TryGetValue(relation.SuccessorId, out var successor) ||
                ScheduleGanttProjection.GlyphFor(predecessor.row.Task.Kind) == GanttRowGlyph.None ||
                ScheduleGanttProjection.GlyphFor(successor.row.Task.Kind) == GanttRowGlyph.None)
            {
                omitted.Add(relation); continue;
            }
            var sourceFinish = relation.Kind is ScheduleRelationKind.FinishToStart or ScheduleRelationKind.FinishToFinish;
            var targetFinish = relation.Kind is ScheduleRelationKind.FinishToFinish or ScheduleRelationKind.StartToFinish;
            var source = Endpoint(predecessor.row, predecessor.index, sourceFinish, timeline, bodyTop);
            var target = Endpoint(successor.row, successor.index, targetFinish, timeline, bodyTop);
            if (!viewport.Contains(source) || !viewport.Contains(target)) { omitted.Add(relation); continue; }

            var sourceLead = source.X + (sourceFinish ? 10 : -10);
            var targetLead = target.X + (targetFinish ? 10 : -10);
            var direction = Math.Sign(target.Y - source.Y);
            var sourceGutter = source.Y + direction * 21;
            var targetGutter = target.Y - direction * 21;
            var first = Math.Min(predecessor.index, successor.index);
            var last = Math.Max(predecessor.index, successor.index);
            var minX = Math.Min(sourceLead, targetLead);
            var maxX = Math.Max(sourceLead, targetLead);
            // Prefer a vertical lane outside bars in the intervening rows; horizontal sections use row gutters.
            for (var i = first; i <= last; i++)
            {
                var row = visibleRows[i];
                if (ScheduleGanttProjection.GlyphFor(row.Task.Kind) == GanttRowGlyph.None) continue;
                minX = Math.Min(minX, Endpoint(row, i, false, timeline, bodyTop).X - 10);
                maxX = Math.Max(maxX, Endpoint(row, i, true, timeline, bodyTop).X + 10);
            }
            var leftFits = minX >= viewport.Left + 2;
            var rightFits = maxX <= viewport.Left + viewport.Width - 2;
            var leftCost = Math.Abs(sourceLead - minX) + Math.Abs(targetLead - minX);
            var rightCost = Math.Abs(sourceLead - maxX) + Math.Abs(targetLead - maxX);
            var lane = leftFits && (!rightFits || leftCost <= rightCost) ? minX : rightFits ? maxX :
                Math.Clamp(leftCost <= rightCost ? minX : maxX, viewport.Left + 2, viewport.Left + Math.Max(2, viewport.Width - 2));
            var points = new[] { source, new(sourceLead, source.Y), new(sourceLead, sourceGutter),
                new GanttPoint(lane, sourceGutter), new(lane, targetGutter), new(targetLead, targetGutter),
                new(targetLead, target.Y), target }.DistinctAdjacent();
            routes.Add(new(relation, predecessor.row, successor.row, points));
        }
        return new(routes, omitted, considered, excluded);
    }

    public static GanttPoint Endpoint(ScheduleTaskRowViewModel row, int visibleIndex, bool finish,
        GanttTimeline timeline, double bodyTop = 0)
    {
        var x = timeline.XFor(row.PlannedStart);
        if (row.Task.Kind == ScheduleTaskKind.Milestone)
            x = timeline.XFor(row.PlannedStart.ToDateTime(new TimeOnly(12, 0))) + (finish ? 7 : -7);
        else if (finish) x += Math.Max(4, timeline.WidthFor(row.PlannedStart, row.PlannedFinish));
        return new(x, bodyTop + visibleIndex * 46 + 23);
    }

    private static IReadOnlyList<GanttPoint> DistinctAdjacent(this IEnumerable<GanttPoint> points)
    {
        var result = new List<GanttPoint>();
        foreach (var point in points) if (result.Count == 0 || result[^1] != point) result.Add(point);
        return result;
    }
}
