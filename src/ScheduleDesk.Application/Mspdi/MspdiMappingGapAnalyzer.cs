using System.Globalization;
using System.Xml;

namespace ScheduleDesk.Application.Mspdi;

/// <summary>
/// Read-only comparison of preserved MSPDI source fields with the published A2 1.1.0 support boundary.
/// This analyzer never creates or invokes a ScheduleCalculationRequest.
/// </summary>
public static class MspdiMappingGapAnalyzer
{
    public static MspdiMappingAnalysis Analyze(MspdiPreflightResult source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (!source.ParseSucceeded)
        {
            var failed = new List<MspdiMappingFinding>();
            foreach (var diagnostic in source.Diagnostics)
            {
                cancellationToken.ThrowIfCancellationRequested();
                failed.Add(new(diagnostic.RuleId, MspdiMappingStatus.MappingBlocked, diagnostic.Severity,
                    diagnostic.SourceTaskUid, diagnostic.FieldPath, null, diagnostic.Message,
                    "修复源XML解析/安全错误后重新预检；当前没有可映射源结构。"));
            }
            return new(MspdiSourceStatus.SourceParseFailed, null, false, failed);
        }

        var findings = new List<MspdiMappingFinding>();
        if (!source.StructurePreviewable)
            Add(findings, "MAP-SOURCE-STRUCTURE", MspdiMappingStatus.MappingBlocked, null, "/Project/Tasks", null,
                "XML可解析，但没有唯一且可展示的任务结构。", "提供唯一Tasks容器及可预览任务记录。");
        else
            Add(findings, "MAP-SOURCE-PREVIEW", MspdiMappingStatus.CandidateOnly, null, "/Project", source.ProjectNameRaw,
                "源文件及任务结构可供只读预览；这只说明数据可见，不表示已获准生成A2 Request。",
                "需另行批准正式的源字段映射与导入流程；本次 CanMapToApprovedA2Request 固定为 false。");

        var taskFieldsBySourcePath = new Dictionary<string, List<MspdiSourceField>>(StringComparer.Ordinal);
        foreach (var sourceField in source.UnrecognizedFields ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? taskPath = SourceTaskPath(sourceField.FieldPath);
            if (taskPath is null) continue;
            if (!taskFieldsBySourcePath.TryGetValue(taskPath, out var fields))
                taskFieldsBySourcePath.Add(taskPath, fields = []);
            fields.Add(sourceField);
        }

        foreach (var task in source.Tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = string.IsNullOrWhiteSpace(task.SourcePath) ? "/Project/Tasks/Task" : task.SourcePath;
            string? uid = task.SourceUidRaw;
            Add(findings, "MAP-TASK-IDENTITY-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, path + "/UID", uid,
                "MSPDI UID 是源身份字段；不能直接替代系统稳定 TaskId，也不能用 ID 或显示行号补造 TaskId。",
                "需要批准源 UID 到内部稳定 TaskId 的受控导入身份规则。");
            if (!string.IsNullOrWhiteSpace(task.SourceIdRaw))
                Add(findings, "MAP-TASK-ID-NOT-IDENTITY", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/ID", task.SourceIdRaw,
                    "MSPDI ID 是源字段且可能随重排变化，不可作为稳定 TaskId。",
                    "决定源 ID 的审计/显示用途及其与 UID 的版本化关联方式。");

            Add(findings, "MAP-WBS-HIERARCHY-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, path + "/OutlineNumber", task.OutlineNumberRaw,
                "OutlineNumber/OutlineLevel 可原样预览；层级与 A2 CPM 活动身份不是同一概念。",
                "需另行定义 WBS 摘要、工作包与 CPM 活动之间的导入契约。");

            if (task.TypeRaw is not null)
                Add(findings, "MAP-TASK-TYPE-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/Type", task.TypeRaw,
                    "MSPDI任务Type原值已保留，但任务类型/工期方式尚未获批映射到内部活动、摘要或执行任务类别。",
                    "按源格式版本确认Type枚举及固定工期、固定工时等语义，再建立版本化映射规则。");

            var kind = MspdiTaskClassification.Classify(task);
            if (kind == MspdiTaskKind.UnresolvedTaskKind)
                Add(findings, "MAP-TASK-KIND-CONFLICT", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/Summary", task.SummaryRaw,
                    "源身份或摘要/里程碑标志不足或冲突，不能推定任务类别。", "人工核对源字段，不得默认映射为活动。");
            if (kind is MspdiTaskKind.ProjectSummary or MspdiTaskKind.WbsSummary)
                Add(findings, "MAP-SUMMARY-ROW-PRESERVED", MspdiMappingStatus.CandidateOnly, uid, path + "/Summary", task.SummaryRaw,
                    "摘要/WBS 行作为源结构保留，不属于 A2 正工期活动；其存在不等同于叶子活动不兼容。",
                    "审查源层级及指向摘要行的逻辑关系语义；不得创建 CPM 活动。");
            if (task.MilestoneRaw == "1" || IsZeroDuration(task.DurationRaw))
                Add(findings, "MAP-MILESTONE-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, path + "/Milestone", task.MilestoneRaw ?? task.DurationRaw,
                    "明确里程碑或零工期记录超出当前 A2 正工期活动支持范围；不能把所有零工期行当作普通活动。",
                    "里程碑/瞬时节点需经独立规则与契约批准。");

            if (kind == MspdiTaskKind.LeafTaskCandidate)
                Add(findings, "MAP-TASK-KIND-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/Summary", task.SummaryRaw,
                    "叶子任务仅是候选审查范围，不代表已获批 CPM 活动或合法 A2 Request。",
                    "仍需逐项完成源字段、日历、日期单位及关系规则的人工决议。");

            if (task.ManualRaw == "1" || task.ManualStartRaw is not null || task.ManualFinishRaw is not null || HasNonEmpty(task, "ManualDuration"))
                Add(findings, "MAP-MANUAL-SCHEDULE-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, path + "/Manual", task.ManualRaw,
                    "手动计划标志或手动日期/工期字段存在；A2 网络计算不支持保留手动排程语义。",
                    "需由用户确认是否拒绝、隔离或另行转换手动计划记录；不得静默转为自动计划。");

            foreach (string field in new[] { "ActualStart", "ActualFinish", "ActualDuration", "ActualWork", "RemainingDuration", "RemainingWork" })
            {
                if (HasNonEmpty(task, field))
                    Add(findings, "MAP-ACTUAL-REMAINING-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, path + "/" + field, task.OtherPlanningFieldsRaw.GetValueOrDefault(field),
                        "实际或剩余工作数据属于 Actual/Remaining Network 语义，超出当前 BaselineNetwork 支持范围。",
                        "必须由后续实际进度核验流程处理，不得并入本次主计划映射。");
            }

            foreach (var (field, raw) in new[] { ("Start", task.StartRaw), ("Finish", task.FinishRaw), ("ConstraintDate", task.ConstraintDateRaw) })
            {
                if (raw is null) continue;
                Add(findings, "MAP-DATETIME-ZONE-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/" + field, raw,
                    HasExplicitOffset(raw)
                        ? "源日期含显式偏移，但它不等同于已批准的合成固定 +08:00 案例，也未形成通用 TZDB/DST 映射。"
                        : "源日期没有显式时区/UTC偏移；不得附加 Windows 本地时区或猜测 +08:00。",
                    "批准来源时区、偏移保留、DST/历史规则及本地时间歧义处理方式后，才能规范化到 A2 秒级瞬时。");
            }

            if (task.DurationRaw is not null)
                Add(findings, "MAP-DURATION-UNIT-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/Duration", task.DurationRaw,
                    "XML duration 原文可预览，但未证明其为 A2 所需的工作时长单位；活动日历、工时/日和精确整数秒转换均不能由字符串猜出。",
                    "批准 MSPDI Duration 与工作秒的单位、项目 MinutesPerWorkingDay、日历和无损转换证据映射。");

            MapConstraint(task, path, uid, findings);
            if (HasNonEmpty(task, "Deadline"))
                Add(findings, "MAP-DEADLINE-SEMANTICS-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/Deadline", task.OtherPlanningFieldsRaw.GetValueOrDefault("Deadline"),
                    "Deadline 是源字段；不能将其当作硬约束或 AnalysisTarget。",
                    "明确软 Deadline、管理目标与 A2 AnalysisTarget 的独立映射规则。");

            if (string.IsNullOrWhiteSpace(task.CalendarUidRaw) || task.CalendarUidRaw == "0")
                Add(findings, "MAP-DEFAULT-CALENDAR-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/CalendarUID", task.CalendarUidRaw,
                    "任务未指向可明确解析的日历；项目默认日历可能继承或受项目级设置控制。",
                    "提供经批准的项目/活动默认日历解析规则与版本来源。");
            else
                Add(findings, "MAP-ACTIVITY-CALENDAR-UNSUPPORTED", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/CalendarUID", task.CalendarUidRaw,
                    "源 CalendarUID 只标识日历定义；其工作周、例外、继承和时区不能等同于 A2 的有限合成 C24/C5/C7。",
                    "逐版本解析并人工批准实际日历和例外语义；不得套用 8 小时工作日或法定节假日。");

            foreach (var link in task.Predecessors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MapRelationship(task, link, path, uid, findings);
            }

            if (taskFieldsBySourcePath.TryGetValue(path, out var taskFields))
            foreach (var sourceField in taskFields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Add(findings, "MAP-UNRECOGNIZED-SOURCE-FIELD", MspdiMappingStatus.MappingNeedsDecision, uid, sourceField.FieldPath, sourceField.RawValue,
                    $"存在当前Reader未赋予业务语义的源字段 {sourceField.FieldName}；保留原值，不忽略其潜在计划影响。",
                    "确认字段是否影响任务类型、日期、日历、资源或逻辑后，再决定是否纳入版本化映射契约。");
            }
        }

        foreach (var calendar in source.Calendars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(findings, "MAP-SOURCE-CALENDAR-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, null, calendar.FieldPath, calendar.DefinitionXml,
                "源日历定义（含继承、工作周、WorkingTime 或例外）不等同于有限合成日历。",
                "解析 CalendarUID/BaseCalendarUID、工作周、例外与日期语义，并对映射规则作人工批准。");
        }

        foreach (var (field, raw) in source.ProjectPlanningFieldsRaw ?? new Dictionary<string, string?>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasValue(raw)) continue;
            Add(findings, "MAP-PROJECT-CALENDAR-OR-TIME-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, null, "/Project/" + field, raw,
                "项目级日历、日期或工时字段可预览，但尚无获批的 MSPDI 到 A2 项目时间基础映射。",
                "确认项目默认日历、MinutesPerWorkingDay、时区和版本来源；不得使用隐含默认值。");
        }

        foreach (var field in source.UnrecognizedFields ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (field.SourceTaskUid is null && SourceTaskPath(field.FieldPath) is null)
            {
                string area = field.FieldName is "Resources" or "Assignments"
                    ? $"源{field.FieldName}包含{field.ChildRecordCount ?? 0}条结构化记录；本轮仅识别容器存在及记录数，未将人员、资源或分配转换为A2负荷/活动字段。"
                    : $"存在当前Reader未赋予业务语义的项目/日历源字段 {field.FieldName}。";
                string rule = field.FieldName is "Resources" or "Assignments" ? "MAP-RESOURCE-ASSIGNMENT-UNRESOLVED" : "MAP-UNRECOGNIZED-SOURCE-FIELD";
                Add(findings, rule, MspdiMappingStatus.MappingNeedsDecision, null, field.FieldPath, field.RawValue,
                    area, "核对该结构对工期、活动身份或资源加载的影响；不得在本轮推导或映射到A2。");
            }
        }

        // The parser remains a source preview only. A2 request production requires a separate approved task.
        var mappingStatus = findings.Any(x => x.Status == MspdiMappingStatus.MappingBlocked)
            ? MspdiMappingStatus.MappingBlocked
            : findings.Any(x => x.Status == MspdiMappingStatus.MappingNeedsDecision)
                ? MspdiMappingStatus.MappingNeedsDecision
                : MspdiMappingStatus.CandidateOnly;
        return new(!source.StructurePreviewable ? MspdiSourceStatus.SourceStructureNotPreviewable : MspdiSourceStatus.SourcePreviewable,
            mappingStatus, false, findings);
    }

    private static void MapConstraint(MspdiTask task, string path, string? uid, List<MspdiMappingFinding> findings)
    {
        if (task.ConstraintTypeRaw is null)
        {
            Add(findings, "MAP-CONSTRAINT-ABSENT-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, path + "/ConstraintType", null,
                "未提供明确任务约束；不根据 Start/Finish 猜测约束。",
                "保持无约束候选，仅待项目时间基础和任务类型决议。");
            return;
        }

        if (task.ConstraintTypeRaw == "4")
            Add(findings, "MAP-SNET-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, path + "/ConstraintType", task.ConstraintTypeRaw,
                "MSPDI ConstraintType=4 表示 Start No Earlier Than，形式上与 A2 SNET 下界相近；日期基准仍待决。",
                "确认 SNET ConstraintDate 的时区、端点与源日期优先级后，才能考虑正式映射。");
        else if (task.ConstraintTypeRaw is "0")
            Add(findings, "MAP-ASAP-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, path + "/ConstraintType", task.ConstraintTypeRaw,
                "源约束值可识别为 ASAP 候选，但不能据此构造项目起点或覆盖其他源约束。",
                "确定项目最早开始日期来源及无显式 ConstraintDate 时的导入语义。");
        else if (task.ConstraintTypeRaw is "1" or "2" or "3" or "5" or "6" or "7")
            Add(findings, "MAP-CONSTRAINT-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, path + "/ConstraintType", task.ConstraintTypeRaw,
                "该源日期约束不在已发布 A2 的 ProjectEarliestStart/SNET 支持白名单中。",
                "需另立契约批准并实现该约束；本轮拒绝静默丢弃或改写。");
        else
            Add(findings, "MAP-CONSTRAINT-TYPE-UNKNOWN", MspdiMappingStatus.MappingNeedsDecision, uid, path + "/ConstraintType", task.ConstraintTypeRaw,
                "ConstraintType 原值不在本分析器已知 MSPDI 枚举内。",
                "核验源格式版本和枚举语义后再分类，不作猜测。");
    }

    private static void MapRelationship(MspdiTask task, MspdiPredecessorLink link, string taskPath, string? uid, List<MspdiMappingFinding> findings)
    {
        if (link.TypeRaw == "1")
            Add(findings, "MAP-FS-CANDIDATE", MspdiMappingStatus.CandidateOnly, uid, link.FieldPath + "/Type", link.TypeRaw,
                "MSPDI 1 是 FS；关系类型形式上与当前 A2 FS 支持相符，但不构成映射授权。",
                "仍需确认前置UID稳定解析、活动/关系日历以及源Lag格式转换。");
        else if (link.TypeRaw is "0" or "2" or "3")
            Add(findings, "MAP-RELATION-TYPE-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, link.FieldPath + "/Type", link.TypeRaw,
                $"MSPDI 源关系枚举 {link.TypeRaw}（{link.TypeLabel}）不属于 A2 当前仅支持的 FS。",
                "不得把 FF/SS/SF 重解释为 FS；需另立计算契约后再导入。");
        else
            Add(findings, "MAP-RELATION-TYPE-UNKNOWN", MspdiMappingStatus.MappingBlocked, uid, link.FieldPath + "/Type", link.TypeRaw,
                "缺失或未知关系类型不能默认映射为 FS。",
                "依据源格式版本核验具体枚举；在确认前阻断映射。");

        if (link.CrossProjectRaw == "1")
            Add(findings, "MAP-CROSS-PROJECT-LINK-UNSUPPORTED", MspdiMappingStatus.MappingBlocked, uid, link.FieldPath + "/CrossProject", link.CrossProjectRaw,
                "跨工程关系超出单工程 A2 Request 的引用边界。",
                "需定义跨工程身份、版本一致性和计算范围；本轮不合并工程。");
        else if (link.CrossProjectRaw is not null and not "0")
            Add(findings, "MAP-CROSS-PROJECT-UNKNOWN", MspdiMappingStatus.MappingNeedsDecision, uid, link.FieldPath + "/CrossProject", link.CrossProjectRaw,
                "CrossProject 原值无法确认为同工程关系。",
                "核验源枚举后再决定关系作用域。");

        if (link.LinkLagRaw is null)
            Add(findings, "MAP-LAG-MISSING", MspdiMappingStatus.MappingNeedsDecision, uid, link.FieldPath + "/LinkLag", null,
                "缺失 LinkLag 不等于 0；不得补造零 Lag。",
                "确认源字段的缺省语义并保留原始字段/来源。");
        else if (long.TryParse(link.LinkLagRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lag))
        {
            Add(findings, "MAP-LAG-RAW-CANDIDATE", lag < 0 ? MspdiMappingStatus.MappingBlocked : MspdiMappingStatus.CandidateOnly,
                uid, link.FieldPath + "/LinkLag", link.LinkLagRaw,
                lag < 0 ? "Lag 原值为负；已发布 A2 不支持负 Lag，且本分析器不换算源单位。" : "Lag 原始整数值保留；原值本身不是 A2 的整数秒 Lag。",
                lag < 0 ? "本轮阻断负 Lag；不得取绝对值或归零。" : "须核验 LagFormat、项目工时单位与 LagCalendar 后，才能进行精确且获批的秒换算。");
            if (lag != 0)
                Add(findings, "MAP-LAG-UNIT-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, link.FieldPath + "/LagFormat", link.LagFormatRaw,
                    link.LagFormatRaw is null ? "LagFormat 缺失；不得假定分钟、小时或工作日。" : "LagFormat 有原值，但本轮没有获批的该 MSPDI 枚举到 A2 工作秒转换。",
                    "批准 LagFormat 枚举解释、MinutesPerWorkingDay 与精确秒转换规则。");
            if (lag > 0)
                Add(findings, "MAP-LAG-CALENDAR-UNRESOLVED", MspdiMappingStatus.MappingNeedsDecision, uid, link.FieldPath + "/LagCalendar", null,
                    "A2 正 Lag 要求明确 LagCalendar；该来源字段并未在 MSPDI Link 中直接提供且不得由活动日历猜测。",
                    "批准关系日历选择规则并记录实际选择来源。");
        }
        else
            Add(findings, "MAP-LAG-INVALID", MspdiMappingStatus.MappingBlocked, uid, link.FieldPath + "/LinkLag", link.LinkLagRaw,
                "LinkLag 原值不能规范化为整数源值。", "修复或保留源错误并阻断映射；不作舍入。");
    }

    private static bool HasNonEmpty(MspdiTask task, string field) =>
        task.OtherPlanningFieldsRaw.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value);
    private static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value);
    private static string? SourceTaskPath(string fieldPath)
    {
        const string prefix = "/Project/Tasks/Task[";
        if (!fieldPath.StartsWith(prefix, StringComparison.Ordinal)) return null;
        int close = fieldPath.IndexOf(']', prefix.Length);
        return close < 0 ? null : fieldPath[..(close + 1)];
    }
    private static bool IsZeroDuration(string? value)
    {
        if (value is null) return false;
        try { return XmlConvert.ToTimeSpan(value) == TimeSpan.Zero; }
        catch (FormatException) { return false; }
    }
    private static bool HasExplicitOffset(string raw)
    {
        if (raw.EndsWith('Z') || raw.Contains('+')) return true;
        int t = raw.IndexOf('T');
        return t >= 0 && raw.LastIndexOf('-') > t;
    }

    private static void Add(List<MspdiMappingFinding> findings, string ruleId, MspdiMappingStatus status,
        string? uid, string path, string? raw, string basis, string decision)
    {
        findings.Add(new(ruleId, status,
            status == MspdiMappingStatus.MappingBlocked ? MspdiDiagnosticSeverity.Blocking :
            status == MspdiMappingStatus.MappingNeedsDecision ? MspdiDiagnosticSeverity.Warning : MspdiDiagnosticSeverity.Informational,
            uid, path, raw, basis, decision));
    }
}
