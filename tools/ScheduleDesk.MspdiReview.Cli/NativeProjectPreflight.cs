using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

// Explicit, observation-only Project export reader. It never produces A2 input or approvals.
internal static partial class NativeProjectPreflight
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxReaderNodes = 300_000;
    private const int MaxSignificantNodes = 160_000;
    private const int MaxDepth = 64;
    private const int MaxAttributes = 250_000;
    private const int MaxValueCharacters = 4_000_000;
    private const int MaxTasks = 50_000;
    private const int MaxLinks = 100_000;
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/project";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static int Run(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: native-preflight <Microsoft-Project-export.xml>");
            return 64;
        }
        string? sha256 = null;
        try
        {
            using var file = File.OpenRead(args[1]);
            Require(file.Length <= MaxBytes, "FILE_LIMIT", "/");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            Require(file.ReadByte() == -1, "INPUT_CHANGED", "/");
            sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var counts = Count(bytes);
            using var reader = NewReader(bytes);
            var root = XDocument.Load(reader, LoadOptions.SetLineInfo).Root!;
            Require(root.Name == Ns + "Project", "PROJECT_NAMESPACE", "/");
            var observations = Inspect(root);
            Console.WriteLine(JsonSerializer.Serialize(new {
                profile = "MSPDI-NATIVE-OBSERVATION-R1", sha256, status = "Observed",
                executable = false, production = false, scheduleImportReady = false,
                a2RequestProduced = false, timestampBasis = "SourceLocalUnresolved",
                counts, observations
            }, Json));
            return 0;
        }
        catch (Rejected e) { return Refusal(e.Code, e.At, sha256, 2); }
        catch (XmlException e) { return Refusal("XML_REJECTED", $"line {e.LineNumber}:{e.LinePosition}", sha256, 2); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Refusal("READ_FAILED", "/", sha256, 3);
        }
    }

    private static int Refusal(string code, string at, string? sha256, int exit)
    {
        Console.WriteLine(JsonSerializer.Serialize(new {
            profile = "MSPDI-NATIVE-OBSERVATION-R1", sha256, status = "Refused",
            executable = false, production = false, scheduleImportReady = false,
            a2RequestProduced = false, diagnostic = new { code, at }, observations = (object?)null
        }, Json));
        return exit;
    }

    private static XmlReader NewReader(byte[] bytes) => XmlReader.Create(new MemoryStream(bytes, writable: false),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = MaxBytes, MaxCharactersFromEntities = 0,
            IgnoreWhitespace = false, CloseInput = true });

    private static object Count(byte[] bytes)
    {
        int readerNodes = 0, significantNodes = 0, attributes = 0, valueCharacters = 0, maxDepth = 0;
        using var reader = NewReader(bytes);
        while (reader.Read())
        {
            Require(++readerNodes <= MaxReaderNodes, "READER_NODE_LIMIT", "/");
            if (reader.NodeType != XmlNodeType.Whitespace)
                Require(++significantNodes <= MaxSignificantNodes, "SIGNIFICANT_NODE_LIMIT", "/");
            maxDepth = Math.Max(maxDepth, reader.Depth);
            Require(maxDepth <= MaxDepth, "DEPTH_LIMIT", "/");
            valueCharacters += reader.Value.Length;
            if (reader.NodeType == XmlNodeType.Element)
            {
                Require(reader.NamespaceURI == Ns.NamespaceName, "FOREIGN_ELEMENT", "/");
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    Require(++attributes <= MaxAttributes, "ATTRIBUTE_LIMIT", "/");
                    Require(reader.NamespaceURI == "http://www.w3.org/2000/xmlns/", "ATTRIBUTE_NOT_SUPPORTED", "/");
                    valueCharacters += reader.Value.Length;
                }
                reader.MoveToElement();
            }
            Require(valueCharacters <= MaxValueCharacters, "VALUE_LIMIT", "/");
        }
        return new { readerNodes, significantNodes, attributes, valueCharacters, maxDepth };
    }

    private static object Inspect(XElement root)
    {
        Expect(root, "SaveVersion", "14");
        Expect(root, "ScheduleFromStart", "1");
        Expect(root, "MultipleCriticalPaths", "0", true);
        Expect(root, "HonorConstraints", "0", true);
        var build = Value(root, "BuildNumber");
        Require(Version.TryParse(build, out var version) && version.Major == 16 && version.Build >= 0 && version.Revision >= 0,
            "PROJECT_BUILD", At(root));
        var projectStart = Local(root, "StartDate");
        var projectFinish = Local(root, "FinishDate");
        Require(projectStart <= projectFinish, "PROJECT_DATES", At(root));
        var calUid = Int(root, "CalendarUID", 1);
        int minutesPerDay = Int(root, "MinutesPerDay", 1);
        int minutesPerWeek = Int(root, "MinutesPerWeek", 1);
        Require(minutesPerDay <= 1440 && minutesPerWeek <= 10080, "CALENDAR_MINUTES", At(root));
        foreach (var section in new[] { "VBAProjects", "ExtendedAttributes", "WBSMasks", "OutlineCodes", "DataLinks" })
            Require(One(root, section, true) is not { } x || !x.HasElements && string.IsNullOrWhiteSpace(x.Value),
                "UNSUPPORTED_SECTION", At(root) + "/" + section);

        var calendars = Container(root, "Calendars", "Calendar").ToArray();
        var calendarIds = calendars.Select(c => Int(c, "UID", 1)).ToArray();
        Require(calendarIds.Length is > 0 and <= 128 && calendarIds.Distinct().Count() == calendarIds.Length
            && calendarIds.Contains(calUid), "CALENDAR_UID", At(root));
        var cal = calendars[Array.IndexOf(calendarIds, calUid)];
        Expect(cal, "IsBaseCalendar", "1");
        Expect(cal, "BaseCalendarUID", "-1");
        Expect(cal, "IsBaselineCalendar", "0", true);
        ChildNames(cal, "UID", "GUID", "Name", "IsBaseCalendar", "BaseCalendarUID", "IsBaselineCalendar", "WeekDays");
        var days = new List<Day>();
        foreach (var day in Container(cal, "WeekDays", "WeekDay"))
        {
            ChildNames(day, "DayType", "DayWorking", "WorkingTimes");
            int n = Int(day, "DayType", 1);
            bool working = Flag(day, "DayWorking");
            var periods = new List<Period>();
            var host = One(day, "WorkingTimes", true);
            if (host is not null)
            {
                ChildNames(host, "WorkingTime");
                int previous = 0;
                foreach (var interval in host.Elements())
                {
                    ChildNames(interval, "FromTime", "ToTime");
                    string from = Value(interval, "FromTime"), to = Value(interval, "ToTime");
                    int start = Minute(interval, from, false), finish = Minute(interval, to, true);
                    Require(start >= previous && start < finish, "CALENDAR_INTERVAL", At(interval));
                    previous = finish;
                    periods.Add(new Period(from, to, finish - start));
                }
            }
            Require(working == (periods.Count > 0) && periods.Count <= 5, "CALENDAR_PERIODS", At(day));
            days.Add(new Day(n, working, periods.ToArray()));
        }
        Require(days.Select(d => d.DayType).Order().SequenceEqual(Enumerable.Range(1, 7))
            && days.Sum(d => d.Periods.Sum(p => p.WorkingMinutes)) == minutesPerWeek, "CALENDAR_WEEK", At(cal));

        var tasks = Container(root, "Tasks", "Task").ToArray();
        Require(tasks.Length is > 1 and <= MaxTasks + 1, "TASK_LIMIT_OR_EMPTY", At(root));
        var observations = new Dictionary<int, TaskObservation>();
        var linkCount = 0;
        var summary = 0;
        var outlineIds = new HashSet<int>();
        var taskFieldNames = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            int uid = Int(task, "UID", 0);
            foreach (var child in task.Elements()) taskFieldNames.Add(child.Name.LocalName);
            Require(!task.Elements().GroupBy(e => e.Name).Any(g => g.Count() > 1 && g.Key != Ns + "PredecessorLink"),
                "DUPLICATE_TASK_FIELD", At(task));
            Expect(task, "Active", "1");
            foreach (var k in new[] { "Manual", "IsNull", "Milestone", "ExternalTask", "IsSubproject", "Recurring",
                "ConstraintType", "PercentComplete", "PercentWorkComplete", "PhysicalPercentComplete", "LevelingDelay",
                "IgnoreResourceCalendar", "IsSubprojectReadOnly", "ResumeValid", "OverAllocated", "DisplayAsSummary" })
                Expect(task, k, "0", true);
            foreach (var k in new[] { "ActualStart", "ActualFinish", "ConstraintDate", "Deadline", "Stop", "Resume",
                "Baseline", "TimephasedData", "SubprojectName", "ExternalTaskProject" })
                Require(One(task, k, true) is null, "UNSUPPORTED_TASK_SEMANTICS", At(task) + "/" + k);
            foreach (var k in new[] { "ActualDuration", "ActualWork", "ActualOvertimeWork", "Work", "RemainingWork" })
                Require(Value(task, k, true) is null or "PT0H0M0S", "NONZERO_WORK_OR_ACTUAL", At(task) + "/" + k);
            var links = task.Elements(Ns + "PredecessorLink").ToArray();
            if (uid == 0)
            {
                Require(++summary == 1 && links.Length == 0, "SUMMARY_ROW", At(task));
                Expect(task, "ID", "0"); Expect(task, "OutlineLevel", "0"); Expect(task, "Summary", "1");
                continue;
            }
            Expect(task, "OutlineLevel", "1"); Expect(task, "Summary", "0");
            Require(Int(task, "CalendarUID", 1) == calUid, "TASK_CALENDAR_REFERENCE", At(task));
            var id = Int(task, "ID", 1);
            Require(outlineIds.Add(id) && !observations.ContainsKey(uid), "DUPLICATE_TASK_ID", At(task));
            var linkObservations = new List<Link>();
            var predecessorIds = new HashSet<int>();
            foreach (var edge in links)
            {
                Require(++linkCount <= MaxLinks, "LINK_LIMIT", At(edge));
                ChildNames(edge, "PredecessorUID", "Type", "CrossProject", "LinkLag", "LagFormat");
                Expect(edge, "Type", "1"); Expect(edge, "CrossProject", "0"); Expect(edge, "LinkLag", "0");
                var format = Value(edge, "LagFormat", true);
                Require(format is null or "7", "LAG_FORMAT", At(edge));
                var pred = Int(edge, "PredecessorUID", 1);
                Require(pred != uid && predecessorIds.Add(pred), "INVALID_LINK", At(edge));
                linkObservations.Add(new Link(pred, "FS", "0", format, At(edge)));
            }
            var start = Local(task, "Start"); var finish = Local(task, "Finish");
            Require(projectStart <= start && start < finish && finish <= projectFinish, "TASK_DATES", At(task));
            var startEarly = Local(task, "EarlyStart"); var finishEarly = Local(task, "EarlyFinish");
            var startLate = Local(task, "LateStart"); var finishLate = Local(task, "LateFinish");
            Require(startEarly <= finishEarly && startLate <= finishLate, "CPM_OBSERVED_DATES", At(task));
            var duration = Value(task, "Duration");
            Require(DurationPattern().IsMatch(duration) && XmlConvert.ToTimeSpan(duration) > TimeSpan.Zero,
                "TASK_DURATION", At(task));
            observations.Add(uid, new TaskObservation(uid, id, Value(task, "Name"), Value(task, "WBS", true),
                calUid, Date(start), Date(finish), duration, Date(startEarly), Date(finishEarly), Date(startLate), Date(finishLate),
                Int(task, "TotalSlack", int.MinValue), Int(task, "FreeSlack", int.MinValue), Flag(task, "Critical"),
                linkObservations.ToArray(), At(task)));
        }
        Require(summary == 1 && observations.Count > 0 && linkCount > 0, "SUMMARY_OR_NETWORK", At(root));
        VerifyDag(observations);
        var resources = Container(root, "Resources", "Resource", true).ToArray();
        Require(resources.Length <= 1, "ACTIVE_RESOURCES", At(root));
        foreach (var resource in resources)
        {
            Expect(resource, "UID", "0"); Expect(resource, "ID", "0");
            Require(Value(resource, "Name", true) is null, "ACTIVE_RESOURCES", At(resource));
            RequireEmptyLoad(resource);
        }
        var assignmentUids = new HashSet<int>();
        var assignmentTasks = new HashSet<int>();
        foreach (var assignment in Container(root, "Assignments", "Assignment", true))
        {
            Require(assignmentUids.Count < MaxTasks, "ASSIGNMENT_LIMIT", At(assignment));
            Expect(assignment, "ResourceUID", "-65535");
            int task = Int(assignment, "TaskUID", 1);
            Require(observations.ContainsKey(task) && assignmentTasks.Add(task)
                && assignmentUids.Add(Int(assignment, "UID", 1)), "ASSIGNMENT_REFERENCE", At(assignment));
            RequireEmptyLoad(assignment);
        }
        return new {
            projectBuild = build, projectStart = Date(projectStart), projectFinish = Date(projectFinish),
            projectCalendar = new { uid = calUid, name = Value(cal, "Name"), minutesPerDay, minutesPerWeek, week = days.OrderBy(d => d.DayType) },
            unusedCalendarCount = calendarIds.Length - 1, projectSummaryCount = summary,
            placeholderResourceCount = resources.Length, placeholderAssignmentCount = assignmentUids.Count,
            taskCount = observations.Count, linkCount, tasks = observations.Values.OrderBy(t => t.Uid),
            sourceFieldInventory = new { root = root.Elements().Select(e => e.Name.LocalName).Distinct().Order(StringComparer.Ordinal),
                tasks = taskFieldNames },
            limits = new[] { "Not an import, review approval or CPM execution.", "Project local timestamps have no resolved zone.",
                "Uninterpreted metadata is not mapped to business state; retain original bytes and SHA-256." }
        };
    }

    private static void VerifyDag(Dictionary<int, TaskObservation> tasks)
    {
        var successors = tasks.Keys.ToDictionary(k => k, _ => new List<int>());
        var remaining = tasks.ToDictionary(p => p.Key, p => p.Value.Predecessors.Length);
        foreach (var task in tasks.Values)
            foreach (var edge in task.Predecessors)
            {
                Require(tasks.TryGetValue(edge.PredecessorUid, out var predecessor), "MISSING_PREDECESSOR", edge.Source);
                Require(string.CompareOrdinal(predecessor!.Finish, task.Start) <= 0, "FS_DATE_ORDER", edge.Source);
                successors[edge.PredecessorUid].Add(task.Uid);
            }
        var queue = new Queue<int>(remaining.Where(p => p.Value == 0).Select(p => p.Key));
        int count = 0;
        while (queue.TryDequeue(out var uid))
        {
            count++;
            foreach (var next in successors[uid]) if (--remaining[next] == 0) queue.Enqueue(next);
        }
        Require(count == tasks.Count, "CYCLIC_NETWORK", "/Project/Tasks");
    }

    private static void RequireEmptyLoad(XElement element)
    {
        foreach (var k in new[] { "Work", "ActualWork", "RemainingWork", "OvertimeWork", "ActualOvertimeWork",
            "RemainingOvertimeWork", "RegularWork", "BudgetWork" })
            Require(Value(element, k, true) is null or "PT0H0M0S", "NONZERO_WORK_OR_ACTUAL", At(element) + "/" + k);
        foreach (var k in new[] { "Cost", "ActualCost", "RemainingCost", "BudgetCost", "PercentWorkComplete", "Delay", "LevelingDelay" })
        {
            var raw = Value(element, k, true);
            Require(raw is null || decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n == 0,
                "NONZERO_COST_OR_DELAY", At(element) + "/" + k);
        }
        Require(One(element, "TimephasedData", true) is null, "ASSIGNMENT_TIMEPHASED", At(element));
    }

    private static XElement? One(XElement x, string key, bool optional = false)
    {
        var fields = x.Elements(Ns + key).Take(2).ToArray();
        Require(fields.Length == 1 || optional && fields.Length == 0, "MISSING_OR_DUPLICATE_FIELD", At(x) + "/" + key);
        return fields.FirstOrDefault();
    }

    private static string Value(XElement x, string key, bool optional = false)
    {
        var node = One(x, key, optional);
        if (node is null) return null!;
        Require(!node.HasElements && !string.IsNullOrWhiteSpace(node.Value) && node.Value.Length <= 4096,
            "INVALID_SCALAR", At(node));
        return node.Value;
    }

    private static void Expect(XElement x, string key, string expected, bool optional = false)
    {
        var raw = Value(x, key, optional);
        Require(raw == expected || optional && raw is null, "UNSUPPORTED_VALUE", At(x) + "/" + key);
    }

    private static int Int(XElement x, string key, int min)
    {
        var raw = Value(x, key);
        Require(int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)
            && n >= min && raw == n.ToString(CultureInfo.InvariantCulture), "INVALID_INTEGER", At(x) + "/" + key);
        return n;
    }

    private static bool Flag(XElement x, string key)
    {
        var raw = Value(x, key);
        Require(raw is "0" or "1", "INVALID_FLAG", At(x) + "/" + key);
        return raw == "1";
    }

    private static DateTime Local(XElement x, string key)
    {
        Require(DateTime.TryParseExact(Value(x, key), "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var value), "INVALID_SOURCE_LOCAL_DATE", At(x) + "/" + key);
        return value;
    }

    private static string Date(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    private static int Minute(XElement owner, string value, bool finish)
    {
        if (finish && value == "24:00:00") return 1440;
        Require(TimeOnly.TryParseExact(value, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            && t.Second == 0, "INVALID_CALENDAR_TIME", At(owner));
        return t.Hour * 60 + t.Minute;
    }

    private static IEnumerable<XElement> Container(XElement parent, string name, string child, bool optional = false)
    {
        var e = One(parent, name, optional);
        if (e is null) return [];
        ChildNames(e, child);
        return e.Elements(Ns + child);
    }

    private static void ChildNames(XElement x, params string[] allowed)
        => Require(x.Elements().All(e => allowed.Contains(e.Name.LocalName, StringComparer.Ordinal)),
            "UNSUPPORTED_CHILD", At(x));

    private static string At(XElement e)
    {
        var line = (IXmlLineInfo)e;
        return $"{e.Name.LocalName}@{line.LineNumber}:{line.LinePosition}";
    }

    private static void Require(bool condition, string code, string at)
    {
        if (!condition) throw new Rejected(code, at);
    }

    [GeneratedRegex(@"\APT[0-9]{1,6}H[0-9]{1,2}M[0-9]{1,2}S\z", RegexOptions.CultureInvariant)]
    private static partial Regex DurationPattern();
    private sealed class Rejected(string code, string at) : Exception { public string Code { get; } = code; public string At { get; } = at; }
    private sealed record Period(string From, string To, int WorkingMinutes);
    private sealed record Day(int DayType, bool Working, Period[] Periods);
    private sealed record Link(int PredecessorUid, string Type, string RawLag, string? RawLagFormat, string Source);
    private sealed record TaskObservation(int Uid, int Id, string Name, string? Wbs, int CalendarUid, string Start,
        string Finish, string RawDuration, string EarlyStart, string EarlyFinish, string LateStart, string LateFinish,
        int TotalSlackTenthMinute, int FreeSlackTenthMinute, bool Critical, Link[] Predecessors, string Source);
}
