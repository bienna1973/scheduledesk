using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ScheduleDesk.Application.Mspdi;

/// <summary>Read-only, bounded MSPDI XML source inspection. It never creates a CPM request or writes project data.</summary>
public sealed class MspdiXmlPreflightReader(MspdiPreflightOptions? options = null) : IMspdiPreflightReader
{
    public const string NamespaceUri = "http://schemas.microsoft.com/project";
    private readonly MspdiPreflightOptions limits = options ?? new MspdiPreflightOptions();
    private static readonly HashSet<string> KnownProjectFields = new(StringComparer.Ordinal)
    { "SaveVersion", "Name", "Title", "CreationDate", "LastSaved", "ScheduleFromStart", "StartDate", "FinishDate", "FYStartDate", "CriticalSlackLimit", "CurrencyDigits", "CurrencySymbol", "CurrencyCode", "CurrencySymbolPosition", "CalendarUID", "DefaultStartTime", "DefaultFinishTime", "MinutesPerDay", "MinutesPerWeek", "DaysPerMonth", "CurrentDate", "StatusDate", "WeekStartDay", "TimeFormat", "HonorConstraints", "EarnedValueMethod", "InsertedProjectsLikeSummary", "MultipleCriticalPaths", "NewTasksEffortDriven", "NewTasksEstimated", "SplitsInProgressTasks", "SpreadActualCosts", "SpreadPercentComplete", "TaskUpdatesResource", "FiscalYearStart", "WeekStartingDay", "MoveCompletedEndsBack", "MoveRemainingStartsBack", "MoveRemainingStartsForward", "MoveCompletedEndsForward", "BaselineForEarnedValue", "AutoAddNewResourcesAndTasks", "Autolink", "MicrosoftProjectServerURL", "Autofilter", "EditCreateSubtasks", "RemoveFileProperties", "AdminProject", "UpdateManuallyScheduledTasksWhenEditingLinks", "KeepTaskOnNearestWorkingTimeWhenMadeAutoScheduled", "ProjectExternallyEdited", "ExtendedAttributes", "Calendars", "Tasks", "Resources", "Assignments" };
    private static readonly HashSet<string> KnownTaskFields = new(StringComparer.Ordinal)
    { "UID", "ID", "Name", "Type", "IsNull", "CreateDate", "Contact", "WBS", "OutlineNumber", "OutlineLevel", "Priority", "Start", "Finish", "Duration", "DurationFormat", "Work", "ResumeValid", "ResumeNoEarlierThan", "Resume", "Stop", "PercentComplete", "PercentWorkComplete", "ActualDuration", "ActualCost", "ActualOvertimeCost", "ActualWork", "ActualOvertimeWork", "RemainingDuration", "RemainingCost", "RemainingWork", "RemainingOvertimeCost", "RemainingOvertimeWork", "ACWP", "CV", "ConstraintType", "CalendarUID", "ConstraintDate", "Deadline", "LevelAssignments", "LevelingCanSplit", "LevelingDelay", "LevelingDelayFormat", "StartVariance", "FinishVariance", "WorkVariance", "CostVariance", "FreeSlack", "TotalSlack", "FixedCost", "FixedCostAccrual", "Critical", "IsSubproject", "SubprojectName", "ExternalTask", "EarlyStart", "EarlyFinish", "LateStart", "LateFinish", "StartSlack", "FinishSlack", "HideBar", "Rollup", "BCWS", "BCWP", "PhysicalPercentComplete", "EarnedValueMethod", "ActualStart", "ActualFinish", "ActualWorkProtected", "ActualOvertimeWorkProtected", "ActualCostProtected", "ActualOvertimeCostProtected", "IsPublished", "StatusManager", "CommitmentType", "Manual", "ManualStart", "ManualFinish", "ManualDuration", "IgnoreResourceCalendar", "Summary", "Milestone", "EffortDriven", "Recurring", "OverAllocated", "Estimated", "StartText", "FinishText", "ExternalProject", "EarlyStartText", "EarlyFinishText", "LateStartText", "LateFinishText", "Baseline1", "Baseline2", "Baseline3", "Baseline4", "Baseline5", "Baseline6", "Baseline7", "Baseline8", "Baseline9", "Baseline10", "PredecessorLink" };
    private static readonly HashSet<string> KnownCalendarFields = new(StringComparer.Ordinal)
    { "UID", "Name", "IsBaseCalendar", "BaseCalendarUID", "WeekDays", "Exceptions" };

    public Task<MspdiPreflightResult> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(path, null, cancellationToken);

    internal async Task<MspdiPreflightResult> ReadAsync(string path, Action<XElement>? observeRoot,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new MspdiPreflightException("请选择一个已存在的MSPDI XML文件。");
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new MspdiPreflightException("文件路径无效。", ex); }

        string extension = Path.GetExtension(fullPath);
        if (extension.Equals(".mpp", StringComparison.OrdinalIgnoreCase))
            return Failure(Path.GetFileName(fullPath), 0, [], "MSPDI-FORMAT-UNSUPPORTED", "二进制MPP文件本轮不支持；请选择Microsoft Project XML（.xml）。");
        if (!extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
            return Failure(Path.GetFileName(fullPath), 0, [], "MSPDI-FORMAT-UNSUPPORTED", "本轮仅支持MS Project XML（.xml）；未尝试解析或转换该文件。");

        byte[] bytes;
        try
        {
            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > limits.MaxFileBytes)
                return Failure(Path.GetFileName(fullPath), stream.Length, [], "MSPDI-LIMIT-FILE-SIZE", $"文件超过{limits.MaxFileBytes}字节上限。");
            using var buffer = new MemoryStream((int)Math.Min(stream.Length, int.MaxValue));
            var block = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(block, cancellationToken)) > 0)
            {
                if (buffer.Length + read > limits.MaxFileBytes)
                    return Failure(Path.GetFileName(fullPath), buffer.Length + read, [], "MSPDI-LIMIT-FILE-SIZE", $"文件超过{limits.MaxFileBytes}字节上限。");
                await buffer.WriteAsync(block.AsMemory(0, read), cancellationToken);
            }
            bytes = buffer.ToArray();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new MspdiPreflightException($"无法只读打开所选文件：{ex.Message}", ex); }

        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string name = Path.GetFileName(fullPath);
        var diagnostics = new List<MspdiDiagnostic>();
        XDocument document;
        try
        {
            ValidateXmlLimits(bytes, cancellationToken);
            using var memory = new MemoryStream(bytes, writable: false);
            using var rawReader = XmlReader.Create(memory, SecureSettings());
            using var reader = new CancellationCheckingXmlReader(rawReader, cancellationToken);
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            string rule = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("prohibit", StringComparison.OrdinalIgnoreCase)
                ? "MSPDI-XML-DTD-PROHIBITED" : "MSPDI-XML-MALFORMED";
            return Failure(name, bytes.LongLength, bytes, rule, $"XML无法安全解析：{ex.Message}");
        }
        catch (InvalidDataException ex)
        { return Failure(name, bytes.LongLength, bytes, "MSPDI-XML-LIMIT-EXCEEDED", ex.Message); }

        XElement? root = document.Root;
        if (root is null || root.Name != XName.Get("Project", NamespaceUri))
            return Failure(name, bytes.LongLength, bytes, "MSPDI-ROOT-NAMESPACE", "根元素必须是命名空间为 http://schemas.microsoft.com/project 的Project。");

        XNamespace ns = NamespaceUri;
        cancellationToken.ThrowIfCancellationRequested();
        string? projectName = ChildValue(root, ns + "Name");
        string? projectTitle = ChildValue(root, ns + "Title");
        string? saveVersion = ChildValue(root, ns + "SaveVersion");
        var calendarElements = new List<XElement>();
        foreach (var container in root.Elements(ns + "Calendars"))
            foreach (var calendar in container.Elements(ns + "Calendar"))
            { cancellationToken.ThrowIfCancellationRequested(); calendarElements.Add(calendar); }
        var taskContainers = root.Elements(ns + "Tasks").ToList();
        if (taskContainers.Count != 1)
            diagnostics.Add(Diag("MSPDI-TASK-CONTAINER", MspdiDiagnosticSeverity.Blocking,
                taskContainers.Count == 0 ? "缺少Tasks容器。" : "存在多个Tasks容器，无法确定唯一任务集合。", null, "/Project/Tasks"));

        var unrecognizedFields = new List<MspdiSourceField>();
        CaptureUnrecognized(root, KnownProjectFields, "/Project", null, ns, unrecognizedFields, cancellationToken);
        CaptureUnmappedStructuredAreas(root, ns, unrecognizedFields, cancellationToken);
        var tasks = new List<MspdiTask>();
        int taskIndex = 0;
        foreach (var container in taskContainers)
            foreach (var element in container.Elements(ns + "Task"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                taskIndex++;
                tasks.Add(ParseTask(element, ns, diagnostics, taskIndex, cancellationToken));
                CaptureUnrecognized(element, KnownTaskFields, $"/Project/Tasks/Task[{taskIndex}]", ChildValue(element, ns + "UID"), ns, unrecognizedFields, cancellationToken);
            }
        if (tasks.Count == 0)
            diagnostics.Add(Diag("MSPDI-TASKS-EMPTY", MspdiDiagnosticSeverity.Blocking, "项目没有Task记录。", null, "/Project/Tasks/Task"));
        if (tasks.Count > limits.MaxTasks)
            diagnostics.Add(Diag("MSPDI-LIMIT-TASKS", MspdiDiagnosticSeverity.Blocking, $"任务数超过{limits.MaxTasks}项上限。", null, "/Project/Tasks/Task"));
        if (tasks.Sum(x => x.Predecessors.Count) > limits.MaxLinks)
            diagnostics.Add(Diag("MSPDI-LIMIT-LINKS", MspdiDiagnosticSeverity.Blocking, $"前置关系数超过{limits.MaxLinks}项上限。", null, "/Project/Tasks/Task/PredecessorLink"));

        var calendars = new List<MspdiCalendar>();
        for (int index = 0; index < calendarElements.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calendars.Add(ParseCalendar(calendarElements[index], ns, index + 1, cancellationToken));
            CaptureUnrecognized(calendarElements[index], KnownCalendarFields, $"/Project/Calendars/Calendar[{index + 1}]", null, ns, unrecognizedFields, cancellationToken);
        }
        foreach (var group in calendars.Where(x => !string.IsNullOrWhiteSpace(x.UidRaw)).GroupBy(x => x.UidRaw!, StringComparer.Ordinal).Where(x => x.Count() > 1))
            diagnostics.Add(Diag("MSPDI-CALENDAR-UID-DUPLICATE", MspdiDiagnosticSeverity.Blocking, $"Calendar UID重复：{group.Key}。", null, "/Project/Calendars/Calendar/UID"));
        var calendarIds = calendars.Where(x => !string.IsNullOrWhiteSpace(x.UidRaw)).Select(x => x.UidRaw!).ToHashSet(StringComparer.Ordinal);
        foreach (var calendar in calendars.Where(x => x.BaseCalendarUidRaw is not null && x.BaseCalendarUidRaw != "0" && !calendarIds.Contains(x.BaseCalendarUidRaw)))
            diagnostics.Add(Diag("MSPDI-CALENDAR-BASE-DANGLING", MspdiDiagnosticSeverity.Warning,
                $"BaseCalendarUID {calendar.BaseCalendarUidRaw} 未匹配日历定义。", null, calendar.FieldPath + "/BaseCalendarUID"));

        var uidGroups = tasks.Where(x => !string.IsNullOrWhiteSpace(x.SourceUidRaw)).GroupBy(x => x.SourceUidRaw!, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(task.SourceUidRaw))
                diagnostics.Add(Diag("MSPDI-TASK-UID-MISSING", MspdiDiagnosticSeverity.Blocking, "任务缺少Source UID。", null, task.SourcePath + "/UID"));
            else if (!long.TryParse(task.SourceUidRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                diagnostics.Add(Diag("MSPDI-TASK-UID-INVALID", MspdiDiagnosticSeverity.Blocking, "Source UID原值不是有效整数；原文保留。", task.SourceUidRaw, task.SourcePath + "/UID"));
            if (string.IsNullOrWhiteSpace(task.SourceIdRaw))
                diagnostics.Add(Diag("MSPDI-TASK-ID-MISSING", MspdiDiagnosticSeverity.Warning, "任务缺少源ID；保留任务但不能用行号补造身份。", task.SourceUidRaw, task.SourcePath + "/ID"));
            else if (!long.TryParse(task.SourceIdRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                diagnostics.Add(Diag("MSPDI-TASK-ID-INVALID", MspdiDiagnosticSeverity.Warning, "源ID原值不是有效整数；保留原文且不用于身份关联。", task.SourceUidRaw, task.SourcePath + "/ID"));
            if (string.IsNullOrWhiteSpace(task.NameRaw))
                diagnostics.Add(Diag("MSPDI-TASK-NAME-MISSING", MspdiDiagnosticSeverity.Blocking, "任务缺少名称字段。", task.SourceUidRaw, task.SourcePath + "/Name"));
            if (string.IsNullOrWhiteSpace(task.OutlineLevelRaw))
                diagnostics.Add(Diag("MSPDI-OUTLINE-LEVEL-MISSING", MspdiDiagnosticSeverity.Warning, "任务缺少OutlineLevel；不推算WBS层级。", task.SourceUidRaw, task.SourcePath + "/OutlineLevel"));
            else if (!int.TryParse(task.OutlineLevelRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                diagnostics.Add(Diag("MSPDI-OUTLINE-LEVEL-INVALID", MspdiDiagnosticSeverity.Blocking, "OutlineLevel原值不是有效整数；不猜测层级。", task.SourceUidRaw, task.SourcePath + "/OutlineLevel"));
            if (task.SummaryRaw == "0")
            {
                foreach (var (value, field) in new[] { (task.StartRaw, "Start"), (task.FinishRaw, "Finish"), (task.DurationRaw, "Duration") })
                    if (value is null) diagnostics.Add(Diag("MSPDI-ACTIVITY-FIELD-MISSING", MspdiDiagnosticSeverity.Blocking,
                        $"非摘要任务缺少{field}原值；未补造。", task.SourceUidRaw, task.SourcePath + "/" + field));
            }
            ValidateFlag(task.SummaryRaw, "Summary", task.SourceUidRaw, diagnostics, task.SourcePath);
            ValidateFlag(task.MilestoneRaw, "Milestone", task.SourceUidRaw, diagnostics, task.SourcePath);

            CheckDate(task.StartRaw, "Start", task.SourceUidRaw, diagnostics, task.SourcePath);
            CheckDate(task.FinishRaw, "Finish", task.SourceUidRaw, diagnostics, task.SourcePath);
            CheckDate(task.ConstraintDateRaw, "ConstraintDate", task.SourceUidRaw, diagnostics, task.SourcePath);
            if (task.StartRaw is not null && task.FinishRaw is not null &&
                DateTime.TryParse(task.StartRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var start) &&
                DateTime.TryParse(task.FinishRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var finish) && finish < start)
                diagnostics.Add(Diag("MSPDI-DATE-ORDER", MspdiDiagnosticSeverity.Blocking, "源Finish早于Start；原文已保留。", task.SourceUidRaw, task.SourcePath + "/Finish"));

            if (!string.IsNullOrWhiteSpace(task.CalendarUidRaw) && task.CalendarUidRaw != "0" && !calendars.Any(c => c.UidRaw == task.CalendarUidRaw))
                diagnostics.Add(Diag("MSPDI-CALENDAR-UNKNOWN", MspdiDiagnosticSeverity.Warning, $"引用未定义的Calendar UID {task.CalendarUidRaw}；未补造日历。", task.SourceUidRaw, task.SourcePath + "/CalendarUID"));
            else if (string.IsNullOrWhiteSpace(task.CalendarUidRaw))
                diagnostics.Add(Diag("MSPDI-CALENDAR-DEFAULT-UNKNOWN", MspdiDiagnosticSeverity.Warning, "未提供活动CalendarUID，项目默认日历语义未知。", task.SourceUidRaw, task.SourcePath + "/CalendarUID"));

            foreach (var link in task.Predecessors)
            {
                if (link.PredecessorUidRaw is null)
                    diagnostics.Add(Diag("MSPDI-LINK-PREDECESSOR-MISSING", MspdiDiagnosticSeverity.Blocking, "前置关系缺少PredecessorUID。", task.SourceUidRaw, link.FieldPath + "/PredecessorUID"));
                else if (!uidGroups.ContainsKey(link.PredecessorUidRaw))
                    diagnostics.Add(Diag("MSPDI-LINK-DANGLING", MspdiDiagnosticSeverity.Blocking, $"前置UID {link.PredecessorUidRaw} 未匹配到项目任务。", task.SourceUidRaw, link.FieldPath + "/PredecessorUID"));
                else if (uidGroups[link.PredecessorUidRaw].Count != 1)
                    diagnostics.Add(Diag("MSPDI-LINK-AMBIGUOUS", MspdiDiagnosticSeverity.Blocking, $"前置UID {link.PredecessorUidRaw} 因重复身份而不唯一。", task.SourceUidRaw, link.FieldPath + "/PredecessorUID"));
                if (link.TypeRaw is null)
                    diagnostics.Add(Diag("MSPDI-LINK-TYPE-MISSING", MspdiDiagnosticSeverity.Blocking, "前置关系缺少Type；不默认解释为FS。", task.SourceUidRaw, link.FieldPath + "/Type"));
                else if (link.TypeLabel is null)
                    diagnostics.Add(Diag("MSPDI-LINK-TYPE-UNSUPPORTED", MspdiDiagnosticSeverity.Blocking, $"无法识别的Type原值“{link.TypeRaw}”；保留原文，不映射为CPM关系。", task.SourceUidRaw, link.FieldPath + "/Type"));
                if (link.LinkLagRaw is null)
                    diagnostics.Add(Diag("MSPDI-LINK-LAG-MISSING", MspdiDiagnosticSeverity.Warning, "未提供LinkLag原值；不按零Lag补齐。", task.SourceUidRaw, link.FieldPath + "/LinkLag"));
                else if (!long.TryParse(link.LinkLagRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    diagnostics.Add(Diag("MSPDI-LINK-LAG-INVALID", MspdiDiagnosticSeverity.Blocking, "LinkLag原值不是有效整数；保留原文。", task.SourceUidRaw, link.FieldPath + "/LinkLag"));
                if (link.LagFormatRaw is null)
                    diagnostics.Add(Diag("MSPDI-LINK-LAG-UNIT-UNKNOWN", MspdiDiagnosticSeverity.Warning, "缺少LagFormat；Lag单位映射待定，不进行换算。", task.SourceUidRaw, link.FieldPath + "/LagFormat"));
                if (link.CrossProjectRaw is not null && link.CrossProjectRaw != "0" && link.CrossProjectRaw != "1")
                    diagnostics.Add(Diag("MSPDI-LINK-CROSSPROJECT-INVALID", MspdiDiagnosticSeverity.Warning, "CrossProject原值不是0/1；不解释跨项目语义。", task.SourceUidRaw, link.FieldPath + "/CrossProject"));
            }
        }

        foreach (var group in uidGroups.Where(x => x.Value.Count > 1))
            diagnostics.Add(Diag("MSPDI-TASK-UID-DUPLICATE", MspdiDiagnosticSeverity.Blocking, $"任务Source UID重复：{group.Key}。", group.Key, "/Project/Tasks/Task/UID"));

        foreach (var group in tasks.Where(x => !string.IsNullOrWhiteSpace(x.SourceIdRaw)).GroupBy(x => x.SourceIdRaw!, StringComparer.Ordinal).Where(x => x.Count() > 1))
            diagnostics.Add(Diag("MSPDI-TASK-ID-DUPLICATE", MspdiDiagnosticSeverity.Warning, $"源ID重复：{group.Key}；不能替代Source UID。", null, "/Project/Tasks/Task/ID"));

        AddCycleDiagnostics(tasks, uidGroups, diagnostics, cancellationToken);
        if (string.IsNullOrWhiteSpace(projectName))
            diagnostics.Add(Diag("MSPDI-PROJECT-NAME-MISSING", MspdiDiagnosticSeverity.Warning, "项目名称缺失；原字段仍为空。", null, "/Project/Name"));
        diagnostics.Add(Diag("MSPDI-TIME-UNIT-UNMAPPED", MspdiDiagnosticSeverity.Informational,
            "Start/Finish时区、Duration单位与LagFormat转换均按源值保留；本轮未形成获批的A2映射。", null, "/Project"));
        diagnostics.Add(Diag("MSPDI-A2-MAPPING-NOT-AUTHORIZED", MspdiDiagnosticSeverity.Informational,
            "本轮只做预检；不会生成或执行正式A2计算请求。", null, "/Project"));

        bool parsed = true;
        // Previewability answers whether the source task rows can be shown. Blocking
        // diagnostics stop approval/mapping, but do not erase the source preview.
        bool structurePreviewable = tasks.Count > 0 && taskContainers.Count == 1;
        cancellationToken.ThrowIfCancellationRequested();
        var projectPlanningFields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (string field in new[] { "CalendarUID", "StartDate", "FinishDate", "StatusDate", "CurrentDate", "DefaultStartTime", "DefaultFinishTime", "MinutesPerDay", "MinutesPerWeek", "DaysPerMonth", "WeekStartDay" })
            projectPlanningFields[field] = ChildValue(root, ns + field);
        observeRoot?.Invoke(root);
        return new(name, bytes.LongLength, hash, DateTimeOffset.UtcNow, "MS Project XML (MSPDI)", projectName, projectTitle, saveVersion,
            tasks, calendars, diagnostics, parsed, structurePreviewable, false, projectPlanningFields, unrecognizedFields);
    }

    private MspdiTask ParseTask(XElement element, XNamespace ns, List<MspdiDiagnostic> diagnostics, int taskIndex, CancellationToken cancellationToken)
    {
        string taskPath = $"/Project/Tasks/Task[{taskIndex}]";
        var links = new List<MspdiPredecessorLink>();
        int i = 0;
        foreach (var link in element.Elements(ns + "PredecessorLink"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            i++;
            string? type = ChildValue(link, ns + "Type");
            links.Add(new(ChildValue(link, ns + "PredecessorUID"), type, RelationshipLabel(type), ChildValue(link, ns + "LinkLag"),
                ChildValue(link, ns + "LagFormat"), ChildValue(link, ns + "CrossProject"), ChildValue(link, ns + "CrossProjectName"),
                $"{taskPath}/PredecessorLink[{i}]"));
        }
        string? duration = ChildValue(element, ns + "Duration");
        if (duration is not null)
        {
            try { _ = XmlConvert.ToTimeSpan(duration); }
            catch (FormatException)
            { diagnostics.Add(Diag("MSPDI-DURATION-INVALID", MspdiDiagnosticSeverity.Blocking, "Duration原值不是可识别的XML duration；保留原文。", ChildValue(element, ns + "UID"), $"{taskPath}/Duration")); }
        }
        return new(ChildValue(element, ns + "UID"), ChildValue(element, ns + "ID"), ChildValue(element, ns + "Type"), ChildValue(element, ns + "Name"),
            ChildValue(element, ns + "OutlineNumber"), ChildValue(element, ns + "OutlineLevel"), ChildValue(element, ns + "Summary"),
            ChildValue(element, ns + "Milestone"), ChildValue(element, ns + "CalendarUID"), ChildValue(element, ns + "Start"),
            ChildValue(element, ns + "Finish"), duration, ChildValue(element, ns + "Manual"), ChildValue(element, ns + "ManualStart"),
            ChildValue(element, ns + "ManualFinish"), ChildValue(element, ns + "ConstraintType"), ChildValue(element, ns + "ConstraintDate"),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ManualDuration"] = ChildValue(element, ns + "ManualDuration"),
                ["Deadline"] = ChildValue(element, ns + "Deadline"),
                ["Priority"] = ChildValue(element, ns + "Priority"),
                ["IgnoreResourceCalendar"] = ChildValue(element, ns + "IgnoreResourceCalendar"),
                ["ActualStart"] = ChildValue(element, ns + "ActualStart"),
                ["ActualFinish"] = ChildValue(element, ns + "ActualFinish"),
                ["ActualDuration"] = ChildValue(element, ns + "ActualDuration"),
                ["ActualWork"] = ChildValue(element, ns + "ActualWork"),
                ["RemainingDuration"] = ChildValue(element, ns + "RemainingDuration"),
                ["RemainingWork"] = ChildValue(element, ns + "RemainingWork"),
                ["Work"] = ChildValue(element, ns + "Work"),
                ["DurationFormat"] = ChildValue(element, ns + "DurationFormat"),
                ["PercentComplete"] = ChildValue(element, ns + "PercentComplete"),
                ["PercentWorkComplete"] = ChildValue(element, ns + "PercentWorkComplete")
            }, links, taskPath);
    }

    private MspdiCalendar ParseCalendar(XElement element, XNamespace ns, int calendarIndex, CancellationToken cancellationToken)
    {
        var values = new List<string>();
        foreach (var workingTime in element.Descendants(ns + "WorkingTime"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            values.Add(string.Join(" | ", workingTime.Elements().Select(x => $"{x.Name.LocalName}={x.Value}")));
        }
        return new(ChildValue(element, ns + "UID"), ChildValue(element, ns + "Name"), ChildValue(element, ns + "IsBaseCalendar"),
            ChildValue(element, ns + "BaseCalendarUID"), values, element.ToString(SaveOptions.DisableFormatting), $"/Project/Calendars/Calendar[{calendarIndex}]");
    }

    private static string? RelationshipLabel(string? raw) => raw switch
    {
        "0" => "Finish-to-Finish (source enum 0)",
        "1" => "Finish-to-Start (source enum 1)",
        "2" => "Start-to-Finish (source enum 2)",
        "3" => "Start-to-Start (source enum 3)",
        _ => null
    };

    private static void ValidateFlag(string? raw, string field, string? uid, List<MspdiDiagnostic> diagnostics, string taskPath)
    {
        if (raw is not null && raw is not ("0" or "1"))
            diagnostics.Add(Diag("MSPDI-FLAG-INVALID", MspdiDiagnosticSeverity.Warning,
                $"{field}原值不是0/1；保留原文，不作布尔推断。", uid, taskPath + "/" + field));
    }

    private static void CheckDate(string? value, string field, string? uid, List<MspdiDiagnostic> diagnostics, string taskPath)
    {
        if (value is null) return;
        string path = taskPath + "/" + field;
        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            diagnostics.Add(Diag("MSPDI-DATE-INVALID", MspdiDiagnosticSeverity.Blocking, $"{field}原值不是可识别的日期时间；保留原文。", uid, path));
        else if (!value.EndsWith('Z') && !HasOffsetSuffix(value))
            diagnostics.Add(Diag("MSPDI-DATETIME-ZONE-UNSPECIFIED", MspdiDiagnosticSeverity.Warning, $"{field}未带时区或UTC偏移；不附加本地时区。", uid, path));
    }

    private static bool HasOffsetSuffix(string text)
    {
        int t = text.IndexOf('T');
        if (t < 0) return false;
        return text.LastIndexOf('+') > t || text.LastIndexOf('-') > t;
    }

    private static void AddCycleDiagnostics(IReadOnlyList<MspdiTask> tasks, IReadOnlyDictionary<string, List<MspdiTask>> uidGroups,
        List<MspdiDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var graph = new Dictionary<string, List<(string Next, string TaskUid, string FieldPath)>>(StringComparer.Ordinal);
        foreach (var uid in uidGroups.Where(x => x.Value.Count == 1).Select(x => x.Key).Order(StringComparer.Ordinal)) graph[uid] = [];
        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(task.SourceUidRaw) || !uidGroups.TryGetValue(task.SourceUidRaw, out var same) || same.Count != 1) continue;
            foreach (var link in task.Predecessors)
                if (link.PredecessorUidRaw is { } p && uidGroups.TryGetValue(p, out var matches) && matches.Count == 1)
                    graph[p].Add((task.SourceUidRaw, task.SourceUidRaw, link.FieldPath));
        }
        foreach (var edges in graph.Values) edges.Sort((a, b) =>
        {
            int next = StringComparer.Ordinal.Compare(a.Next, b.Next);
            return next != 0 ? next : StringComparer.Ordinal.Compare(a.FieldPath, b.FieldPath);
        });

        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in graph.Keys.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.ContainsKey(root)) continue;
            state[root] = 1;
            var stack = new Stack<(string Uid, int NextEdge)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var frame = stack.Pop();
                var edges = graph[frame.Uid];
                if (frame.NextEdge >= edges.Count)
                {
                    state[frame.Uid] = 2;
                    continue;
                }
                stack.Push((frame.Uid, frame.NextEdge + 1));
                var edge = edges[frame.NextEdge];
                if (!state.TryGetValue(edge.Next, out int nextState))
                {
                    state[edge.Next] = 1;
                    stack.Push((edge.Next, 0));
                }
                else if (nextState == 1 && reported.Add(frame.Uid + "->" + edge.Next + "@" + edge.FieldPath))
                    diagnostics.Add(Diag("MSPDI-LINK-CYCLE", MspdiDiagnosticSeverity.Blocking,
                        $"检测到任务依赖环：{frame.Uid} → {edge.Next}。", edge.TaskUid, edge.FieldPath));
            }
        }
    }

    private void ValidateXmlLimits(byte[] bytes, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, SecureSettings());
        int nodes = 0, attributes = 0, maxDepth = 0;
        long chars = 0;
        while (reader.Read())
        {
            if ((nodes & 0xff) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (++nodes > limits.MaxNodes) throw new InvalidDataException($"XML节点数超过{limits.MaxNodes}上限。");
            maxDepth = Math.Max(maxDepth, reader.Depth);
            if (maxDepth > limits.MaxDepth) throw new InvalidDataException($"XML深度超过{limits.MaxDepth}层上限。");
            chars += reader.Value.Length;
            if (reader.NodeType == XmlNodeType.Element && reader.HasAttributes)
            {
                while (reader.MoveToNextAttribute())
                {
                    if ((attributes & 0xff) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (++attributes > limits.MaxAttributes) throw new InvalidDataException($"XML属性数超过{limits.MaxAttributes}上限。");
                    chars += reader.Value.Length;
                }
                reader.MoveToElement();
            }
            if (chars > limits.MaxValueCharacters) throw new InvalidDataException($"XML文本和属性累计长度超过{limits.MaxValueCharacters}字符。");
        }
    }

    private XmlReaderSettings SecureSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = limits.MaxXmlCharacters,
        MaxCharactersFromEntities = 0,
        IgnoreComments = false,
        IgnoreWhitespace = false,
        CheckCharacters = true,
        CloseInput = false
    };

    private static string? ChildValue(XElement parent, XName name) => parent.Elements(name).FirstOrDefault()?.Value;

    private static void CaptureUnrecognized(XElement parent, HashSet<string> knownFields, string parentPath,
        string? taskUid, XNamespace expectedNamespace, List<MspdiSourceField> output, CancellationToken cancellationToken)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in parent.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string localName = child.Name.LocalName;
            occurrences.TryGetValue(localName, out int occurrence);
            occurrence++;
            occurrences[localName] = occurrence;
            if (child.Name.Namespace == expectedNamespace && knownFields.Contains(localName)) continue;
            string suffix = occurrence == 1 ? localName : $"{localName}[{occurrence}]";
            output.Add(new(taskUid, parentPath + "/" + suffix, localName, child.Value));
        }
    }

    private static void CaptureUnmappedStructuredAreas(XElement root, XNamespace ns, List<MspdiSourceField> output, CancellationToken cancellationToken)
    {
        foreach (var (containerName, recordName) in new[] { ("Resources", "Resource"), ("Assignments", "Assignment") })
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = 0;
            foreach (var container in root.Elements(ns + containerName))
                foreach (var record in container.Elements(ns + recordName))
                { cancellationToken.ThrowIfCancellationRequested(); count++; }
            if (count > 0)
                output.Add(new(null, "/Project/" + containerName, containerName, null, count));
        }
    }

    private static MspdiDiagnostic Diag(string id, MspdiDiagnosticSeverity severity, string message, string? uid, string path) => new(id, severity, message, uid, path);

    private static MspdiPreflightResult Failure(string name, long length, byte[] bytes, string rule, string message)
    {
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new(name, length, hash, DateTimeOffset.UtcNow, "MS Project XML (MSPDI)", null, null, null,
            [], [], [Diag(rule, MspdiDiagnosticSeverity.Blocking, message, null, "/")], false, false, false);
    }
}

/// <summary>Checks cancellation during XDocument materialization, not only during the preceding limits scan.</summary>
internal sealed class CancellationCheckingXmlReader(XmlReader inner, CancellationToken cancellationToken) : XmlReader, IXmlLineInfo
{
    public int LineNumber => (inner as IXmlLineInfo)?.LineNumber ?? 0;
    public int LinePosition => (inner as IXmlLineInfo)?.LinePosition ?? 0;
    public bool HasLineInfo() => inner is IXmlLineInfo info && info.HasLineInfo();

    public override int AttributeCount => inner.AttributeCount;
    public override string BaseURI => inner.BaseURI;
    public override int Depth => inner.Depth;
    public override bool EOF => inner.EOF;
    public override bool HasValue => inner.HasValue;
    public override bool IsEmptyElement => inner.IsEmptyElement;
    public override string LocalName => inner.LocalName;
    public override string Name => inner.Name;
    public override string NamespaceURI => inner.NamespaceURI;
    public override XmlNodeType NodeType => inner.NodeType;
    public override string Prefix => inner.Prefix;
    public override ReadState ReadState => inner.ReadState;
    public override string Value => inner.Value;
    public override string XmlLang => inner.XmlLang;
    public override XmlSpace XmlSpace => inner.XmlSpace;
    public override XmlNameTable NameTable => inner.NameTable;
    public override bool CanResolveEntity => inner.CanResolveEntity;
    public override string GetAttribute(int i) => inner.GetAttribute(i);
    public override string? GetAttribute(string name) => inner.GetAttribute(name);
    public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
    public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
    public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
    public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
    public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
    public override bool MoveToElement() => inner.MoveToElement();
    public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
    public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
    public override bool ReadAttributeValue() => inner.ReadAttributeValue();
    public override void ResolveEntity() => inner.ResolveEntity();
    public override void Close() => inner.Close();
    public override bool Read()
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.Read();
    }
}
