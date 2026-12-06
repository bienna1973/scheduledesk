using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ScheduleDesk.Application.Mspdi;

public sealed record MspdiPlanConfiguration(string Offset, string Calendar, int CalendarUid,
    string CoverageStart, string CoverageEnd);
public sealed record MspdiPlanLocation(string Path, int Line, int Column);
public sealed record MspdiPlanIssue(string Code, MspdiPlanLocation Source, string Reason);
public sealed record MspdiPlanCalendar(int Uid, string Name, string Kind, string FixedOffset,
    string CoverageStart, string CoverageEnd, int DailyStartSecond, int DailyEndSecond,
    MspdiPlanLocation DefinitionSource, MspdiPlanLocation ProjectReferenceSource,
    IReadOnlyList<(int StartSecond, int EndSecond)>? DailyShifts = null);
public sealed record MspdiPlanDate(string SourceValue, string Utc, MspdiPlanLocation Source);
public sealed record MspdiPlanActivity(int SourceUid, string Name, int CalendarUid, string DurationSourceValue,
    long DurationSeconds, MspdiPlanDate RecordedStart, MspdiPlanDate RecordedFinish,
    MspdiPlanLocation UidSource, MspdiPlanLocation NameSource, MspdiPlanLocation CalendarSource,
    MspdiPlanLocation DurationSource);
public sealed record MspdiPlanProjection(string Name, MspdiPlanLocation NameSource, string SaveVersion,
    MspdiPlanLocation SaveVersionSource, MspdiPlanCalendar Calendar,
    IReadOnlyList<MspdiPlanActivity> Activities, IReadOnlyList<MspdiFs0Relation> Relations);

internal sealed class MspdiPlanSource
{
    private const string ProjectPath = "/Project";
    private const string CalendarPath = "/Project/Calendars/Calendar[1]";
    private const int DaySeconds = 86400;
    private static readonly XNamespace Ns = MspdiXmlPreflightReader.NamespaceUri;
    private static readonly Regex DurationPattern =
        new(@"\APT(?:(?<h>[0-9]+)H)?(?:(?<m>[0-9]+)M)?(?:(?<s>[0-9]+)S)?\z", RegexOptions.CultureInvariant);
    private readonly MspdiPlanConfiguration configuration;
    private readonly List<MspdiPlanIssue> issues;
    private readonly bool allowShiftCalendar;
    private List<(int StartSecond, int EndSecond)>? firstDayShifts;
    private DateTimeOffset coverageStart;
    private DateTimeOffset coverageEnd;

    public MspdiPlanSource(MspdiPlanConfiguration configuration, List<MspdiPlanIssue> issues, bool allowShiftCalendar = false)
    {
        this.configuration = configuration;
        this.issues = issues;
        this.allowShiftCalendar = allowShiftCalendar;
    }

    private static readonly string[] PlantProjectOptionalFields =
    [
        "ActualsInSync", "AdminProject", "Assignments", "AutoAddNewResourcesAndTasks", "Autolink",
        "BaselineForEarnedValue", "BuildNumber", "CreationDate", "CriticalSlackLimit", "CurrencyCode",
        "CurrencyDigits", "CurrencySymbol", "CurrencySymbolPosition", "CurrentDate", "DataLinks",
        "DaysPerMonth", "DefaultFinishTime", "DefaultFixedCostAccrual", "DefaultOvertimeRate",
        "DefaultStandardRate", "DefaultStartTime", "DefaultTaskEVMethod", "DefaultTaskType",
        "Drawings", "DurationFormat", "EditableActualCosts", "ExtendedAttributes", "ExtendedCreationDate",
        "FYStartDate", "Filters", "FinishDate", "FiscalYearStart", "GUID", "Groups", "HonorConstraints",
        "InsertedProjectsLikeSummary", "KeepTaskOnNearestWorkingTimeWhenMadeAutoScheduled", "LastSaved",
        "Maps", "MicrosoftProjectServerURL", "MinutesPerDay", "MinutesPerWeek", "MoveCompletedEndsBack",
        "MoveCompletedEndsForward", "MoveRemainingStartsBack", "MoveRemainingStartsForward",
        "MultipleCriticalPaths", "NewTaskStartDate", "NewTasksAreManual", "NewTasksEffortDriven",
        "NewTasksEstimated", "OutlineCodes", "ProjectExternallyEdited", "RemoveFileProperties",
        "Reports", "Resources", "ScheduleFromStart", "SplitsInProgressTasks", "SpreadActualCost",
        "SpreadPercentComplete", "StartDate", "Tables", "TaskUpdatesResource", "Title",
        "UpdateManuallyScheduledTasksWhenEditingLinks", "VBAProjects", "Views", "WBSMasks",
        "WeekStartDay", "WorkFormat"
    ];

    private static readonly string[] PlantTaskOptionalFields =
    [
        "ExternalTask", "IsSubproject", "IsNull", "Milestone",
        "ACWP", "Active", "ActualCost", "ActualDuration", "ActualOvertimeCost", "ActualOvertimeWork",
        "ActualWork", "BCWP", "BCWS", "CV", "CommitmentType", "ConstraintType", "Cost", "CreateDate",
        "Critical", "DisplayAsSummary", "DurationFormat", "EarlyFinish", "EarlyStart",
        "EarnedValueMethod", "EffortDriven", "Estimated", "FinishSlack", "FinishVariance",
        "FixedCost", "FixedCostAccrual", "FreeSlack", "FreeformDurationFormat", "GUID", "HideBar",
        "ID", "IgnoreResourceCalendar", "IsPublished", "IsSubprojectReadOnly", "LateFinish", "LateStart",
        "LevelAssignments", "LevelingCanSplit", "LevelingDelay", "LevelingDelayFormat",
        "ManualDuration", "ManualFinish", "ManualStart", "OutlineLevel", "OutlineNumber",
        "OverAllocated", "OvertimeCost", "OvertimeWork", "PercentComplete", "PercentWorkComplete",
        "PhysicalPercentComplete", "Priority", "Recurring", "RegularWork", "RemainingCost",
        "RemainingDuration", "RemainingOvertimeCost", "RemainingOvertimeWork", "RemainingWork",
        "ResumeValid", "Rollup", "StartSlack", "StartVariance", "TotalSlack", "Type", "WBS",
        "Work", "WorkVariance"
    ];

    public MspdiPlanProjection? Read(XElement root, CancellationToken cancellationToken)
    {
        if (!CheckConfiguration())
            return null;
        string[] projectOptional = allowShiftCalendar ? PlantProjectOptionalFields : [];
        if (!Fields(root, ProjectPath, ["SaveVersion", "Name", "CalendarUID", "Calendars", "Tasks"], projectOptional, null))
            return null;
        if (allowShiftCalendar && root.Element(Ns + "ScheduleFromStart") is { } sfs && Scalar(sfs, ProjectPath + "/ScheduleFromStart") != "1")
            Add("ScheduleFromStart", sfs, ProjectPath + "/ScheduleFromStart", "Synthetic plant profile requires ScheduleFromStart=1.");

        XElement saveVersion = root.Element(Ns + "SaveVersion")!;
        if (Scalar(saveVersion, ProjectPath + "/SaveVersion") != "14")
            Add("SaveVersion", saveVersion, ProjectPath + "/SaveVersion", "Expected the reviewed synthetic SaveVersion 14 profile.");
        XElement projectName = root.Element(Ns + "Name")!;
        XElement calendarReference = root.Element(Ns + "CalendarUID")!;
        string? name = Scalar(projectName, ProjectPath + "/Name");
        if (string.IsNullOrWhiteSpace(name))
            Add("ProjectName", projectName, ProjectPath + "/Name", "Expected a source project name.");
        if (Scalar(calendarReference, ProjectPath + "/CalendarUID") != CalendarUidText)
            Add("CalendarReference", calendarReference, ProjectPath + "/CalendarUID", "Project calendar UID must equal the configured calendar UID.");

        var calendar = ReadCalendar(root.Element(Ns + "Calendars")!, calendarReference);
        var activities = ReadActivities(root.Element(Ns + "Tasks")!, cancellationToken);
        return issues.Count == 0 ? new(name!, Locate(projectName, ProjectPath + "/Name"), "14",
            Locate(saveVersion, ProjectPath + "/SaveVersion"), calendar!, activities, []) : null;
    }

    private string CalendarUidText => configuration.CalendarUid.ToString(CultureInfo.InvariantCulture);

    private bool CheckConfiguration()
    {
        if (configuration.Offset != "+08:00")
            Add("Configuration", null, "/configuration/offset", "Expected the fixed +08:00 test offset.");
        string expectedCal = allowShiftCalendar ? "SHIFT_7D" : "C24";
        if (configuration.Calendar != expectedCal || configuration.CalendarUid <= 0)
            Add("Configuration", null, "/configuration/calendar", $"Expected {expectedCal} with a positive calendar UID.");
        if (!TryDate(configuration.CoverageStart, out coverageStart))
            Add("Coverage", null, "/configuration/coverageStart", "Expected a second-precision +08:00 coverage start.");
        if (!TryDate(configuration.CoverageEnd, out coverageEnd))
            Add("Coverage", null, "/configuration/coverageEnd", "Expected a second-precision +08:00 coverage end.");
        if (coverageStart >= coverageEnd)
            Add("Coverage", null, "/configuration/coverageEnd", "Coverage end must follow coverage start.");
        return issues.Count == 0;
    }

    private MspdiPlanCalendar? ReadCalendar(XElement calendars, XElement reference)
    {
        const string path = ProjectPath + "/Calendars";
        if (!Fields(calendars, path, [], [], "Calendar"))
            return null;
        var allCalendars = calendars.Elements(Ns + "Calendar").ToArray();
        if (!allowShiftCalendar && allCalendars.Length != 1)
        {
            Add("CalendarDefinition", calendars, path, "Expected exactly one Calendar element.");
            return null;
        }
        XElement? calendar = allowShiftCalendar
            ? allCalendars.FirstOrDefault(c => c.Element(Ns + "UID")?.Value == CalendarUidText)
            : allCalendars.FirstOrDefault();
        if (calendar is null)
        {
            Add("CalendarReference", calendars, path, "Configured CalendarUID was not found in Calendars.");
            return null;
        }
        string[] calOptional = allowShiftCalendar
            ? ["BaseCalendarUID", "GUID", "IsBaselineCalendar"]
            : ["BaseCalendarUID"];
        if (!Fields(calendar, CalendarPath, ["UID", "Name", "IsBaseCalendar", "WeekDays"], calOptional, null))
            return null;

        if (Value(calendar, CalendarPath, "UID") != CalendarUidText)
            Add("CalendarReference", calendar, CalendarPath + "/UID", "Calendar definition UID must equal the configured UID.");
        string? name = Value(calendar, CalendarPath, "Name");
        if (string.IsNullOrWhiteSpace(name))
            Add("CalendarDefinition", calendar, CalendarPath + "/Name", "Expected a non-empty calendar name.");
        if (Value(calendar, CalendarPath, "IsBaseCalendar") != "1")
            Add("CalendarDefinition", calendar, CalendarPath + "/IsBaseCalendar", "Expected an explicit base calendar.");
        if (calendar.Element(Ns + "BaseCalendarUID") is { } inherited &&
            Scalar(inherited, CalendarPath + "/BaseCalendarUID") != "-1")
            Add("CalendarDefinition", inherited, CalendarPath + "/BaseCalendarUID", "Expected no inherited calendar (absent or -1).");

        ReadWeek(calendar.Element(Ns + "WeekDays")!);
        bool isShift = allowShiftCalendar && firstDayShifts is { Count: > 0 };
        string kind = isShift
            ? "SHIFT_7D_" + string.Join("_", firstDayShifts!.Select(s =>
                $"{TimeSpan.FromSeconds(s.StartSecond):hhmm}-{TimeSpan.FromSeconds(s.EndSecond):hhmm}"))
            : "C24";
        return new(configuration.CalendarUid, name ?? "", kind, configuration.Offset,
            configuration.CoverageStart, configuration.CoverageEnd,
            isShift ? firstDayShifts![0].StartSecond : 0,
            isShift ? firstDayShifts![^1].EndSecond : DaySeconds,
            Locate(calendar, CalendarPath), Locate(reference, ProjectPath + "/CalendarUID"),
            isShift ? firstDayShifts : null);
    }

    private void ReadWeek(XElement week)
    {
        const string path = CalendarPath + "/WeekDays";
        if (!Fields(week, path, [], [], "WeekDay"))
            return;
        var days = week.Elements().ToArray();
        if (days.Length != 7)
        {
            Add("CalendarCoverage", week, path, "Expected seven explicit working days.");
            return;
        }

        var daysSeen = new HashSet<int>();
        for (int index = 0; index < days.Length; index++)
        {
            XElement day = days[index];
            string dayPath = Indexed(path, "WeekDay", index);
            if (!Fields(day, dayPath, ["DayType", "DayWorking", "WorkingTimes"], [], null))
                continue;
            if (!TryPositiveUid(Value(day, dayPath, "DayType"), out int dayType) ||
                dayType > 7 || !daysSeen.Add(dayType))
                Add("CalendarDay", day, dayPath + "/DayType", "Expected one occurrence of each DayType from 1 through 7.");
            if (Value(day, dayPath, "DayWorking") != "1")
                Add("CalendarDay", day, dayPath + "/DayWorking", "Expected an explicitly working day.");
            ReadIntervals(day.Element(Ns + "WorkingTimes")!, dayPath + "/WorkingTimes");
        }
    }

    private void ReadIntervals(XElement intervals, string path)
    {
        if (!Fields(intervals, path, [], [], "WorkingTime"))
            return;
        var windows = intervals.Elements().ToArray();
        if (windows.Length is < 1 or > 5)
        {
            Add("CalendarCoverage", intervals, path, "Expected one through five adjacent working periods.");
            return;
        }

        int previousEnd = 0;
        var dayShifts = new List<(int StartSecond, int EndSecond)>();
        for (int index = 0; index < windows.Length; index++)
        {
            XElement window = windows[index];
            string windowPath = Indexed(path, "WorkingTime", index);
            if (!Fields(window, windowPath, ["FromTime", "ToTime"], [], null))
                return;
            if (!TryClock(Value(window, windowPath, "FromTime"), out int start) ||
                !TryClock(Value(window, windowPath, "ToTime"), out int end) ||
                (!allowShiftCalendar && start != previousEnd) ||
                (allowShiftCalendar && start < previousEnd) ||
                end <= start)
            {
                Add("CalendarCoverage", window, windowPath, "Working periods must be ordered, non-overlapping and non-empty.");
                return;
            }
            dayShifts.Add((start, end));
            previousEnd = end;
        }
        if (!allowShiftCalendar && previousEnd != DaySeconds)
            Add("CalendarCoverage", intervals, path, "The day's final endpoint must be explicit 24:00:00.");
        if (allowShiftCalendar)
        {
            if (firstDayShifts is null) firstDayShifts = dayShifts;
            else if (!firstDayShifts.SequenceEqual(dayShifts))
                Add("CalendarCoverage", intervals, path, "All seven working days must share identical shift WorkingTimes.");
        }
    }

    private IReadOnlyList<MspdiPlanActivity> ReadActivities(XElement tasks, CancellationToken cancellationToken)
    {
        const string path = ProjectPath + "/Tasks";
        if (!Fields(tasks, path, [], [], "Task"))
            return [];

        var activities = new List<MspdiPlanActivity>();
        var seen = new HashSet<int>();
        int index = 0;
        foreach (var task in tasks.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string taskPath = Indexed(path, "Task", index++);
            var activity = ReadActivity(task, taskPath, seen);
            if (activity is not null)
                activities.Add(activity);
        }

        if (index == 0)
            Add("NoActivities", tasks, path, "Expected at least one leaf activity.");
        return activities;
    }

    private MspdiPlanActivity? ReadActivity(XElement task, string path, HashSet<int> seen)
    {
        string[] taskOptional = allowShiftCalendar
            ? PlantTaskOptionalFields
            : ["ExternalTask", "IsSubproject", "IsNull", "Milestone"];
        if (!Fields(task, path, ["UID", "Name", "Summary", "Manual", "CalendarUID", "Start", "Finish", "Duration"],
                taskOptional, "PredecessorLink"))
            return null;

        if (allowShiftCalendar && task.Element(Ns + "Summary")?.Value == "1")
        {
            if (task.Element(Ns + "ActualStart") is not null || task.Element(Ns + "ActualFinish") is not null ||
                task.Element(Ns + "ConstraintDate") is not null)
                Add("SummaryTask", task, path, "Summary task must not carry actuals or constraint dates.");
            return null;
        }

        int count = issues.Count;
        if (!TryPositiveUid(Value(task, path, "UID"), out int uid) || !seen.Add(uid))
            Add("Identity", task, path + "/UID", "Expected a unique canonical positive source UID.");
        string? name = Value(task, path, "Name");
        if (string.IsNullOrWhiteSpace(name))
            Add("ActivityName", task, path + "/Name", "Expected a non-empty activity name.");
        foreach (var field in new[] { "Summary", "Manual", "ExternalTask", "IsSubproject", "IsNull", "Milestone" })
        {
            if (task.Element(Ns + field) is { } flag && Scalar(flag, path + "/" + field) != "0")
                Add("LeafActivity", flag, path + "/" + field, "Only local, automatic, non-summary, non-milestone activities are supported.");
        }
        if (allowShiftCalendar && task.Element(Ns + "ConstraintType") is { } ct && Scalar(ct, path + "/ConstraintType") != "0")
            Add("ConstraintType", ct, path + "/ConstraintType", "Synthetic plant profile requires ConstraintType=0.");
        if (Value(task, path, "CalendarUID") != CalendarUidText)
            Add("CalendarReference", task, path + "/CalendarUID", "Activity calendar UID must equal the sole configured and defined calendar UID.");

        string? rawDuration = Value(task, path, "Duration");
        if (!TryDuration(rawDuration, out long duration))
            Add("Duration", task, path + "/Duration", "Expected positive PT hours, minutes or seconds with an exact whole-second result.");
        string? rawStart = Value(task, path, "Start");
        string? rawFinish = Value(task, path, "Finish");
        bool startValid = ReadDate(rawStart, task, path + "/Start", out var start);
        bool finishValid = ReadDate(rawFinish, task, path + "/Finish", out var finish);
        if (startValid && finishValid)
        {
            if (start < coverageStart || start >= coverageEnd)
                Add("Coverage", task, path + "/Start", "Recorded start is outside the configured coverage.");
            if (finish <= start || finish > coverageEnd)
                Add("DateOrder", task, path + "/Finish", "Recorded finish must follow start and be within coverage.");
            else if (!allowShiftCalendar && duration > 0 && (finish - start).Ticks / TimeSpan.TicksPerSecond != duration)
                Add("DurationMismatch", task, path + "/Duration", "Recorded start-to-finish interval differs from duration on the continuous calendar.");
        }

        if (issues.Count != count)
            return null;

        MspdiPlanLocation At(string field) => Locate(task.Element(Ns + field)!, path + "/" + field);
        return new(uid, name!, configuration.CalendarUid, rawDuration!, duration,
            new(rawStart!, Utc(start), At("Start")), new(rawFinish!, Utc(finish), At("Finish")),
            At("UID"), At("Name"), At("CalendarUID"), At("Duration"));
    }

    private bool ReadDate(string? value, XElement element, string path, out DateTimeOffset date)
    {
        if (TryDate(value, out date, allowShiftCalendar))
            return true;
        Add("DateOffset", element, path, allowShiftCalendar
            ? "Expected a valid second-precision date with +08:00 or local ISO-8601 format."
            : "Expected a valid second-precision date with explicit +08:00 offset.");
        return false;
    }

    private bool Fields(XElement parent, string path, string[] required, string[] optional, string? repeated)
    {
        int count = issues.Count;
        if (HasAttributes(parent) || parent.Nodes().OfType<XText>().Any(x => !string.IsNullOrWhiteSpace(x.Value)))
            Add("UnexpectedContent", parent, path, "Unexpected attributes or mixed content in a structured field.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in parent.Elements())
        {
            string name = field.Name.LocalName;
            if (field.Name.Namespace != Ns || (name != repeated && !required.Contains(name) && !optional.Contains(name)))
                Add("UnsupportedField", field, path + "/" + name, "Unsupported or foreign-namespace source field.");
            else if (name != repeated && !seen.Add(name))
                Add("DuplicateField", field, path + "/" + name, "Duplicate source field.");
        }
        foreach (string name in required.Where(x => !seen.Contains(x)))
            Add("MissingField", parent, path + "/" + name, "Required source field is missing.");
        return count == issues.Count;
    }

    private string? Value(XElement parent, string path, string name) => Scalar(parent.Element(Ns + name)!, path + "/" + name);

    private string? Scalar(XElement element, string path)
    {
        if (!element.HasElements && !HasAttributes(element))
            return element.Value;
        Add("NonScalar", element, path, "Expected a scalar field without attributes or child elements.");
        return null;
    }

    private static bool HasAttributes(XElement element) => element.Attributes().Any(x => !x.IsNamespaceDeclaration);

    private void Add(string code, XElement? element, string path, string reason) =>
        issues.Add(new(code, Locate(element, path), reason));

    internal static MspdiPlanLocation Locate(XElement? element, string path)
    {
        var location = element as IXmlLineInfo;
        return new(path, location?.LineNumber ?? 0, location?.LinePosition ?? 0);
    }

    private static string Indexed(string path, string name, int index) =>
        FormattableString.Invariant($"{path}/{name}[{index + 1}]");

    private static bool TryPositiveUid(string? value, out int uid) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uid) && uid > 0 &&
        value == uid.ToString(CultureInfo.InvariantCulture);

    private static bool TryDate(string? value, out DateTimeOffset date, bool allowImplicitOffset = false)
    {
        date = default;
        if (value is { Length: 25 } && value.EndsWith("+08:00", StringComparison.Ordinal))
            return DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        if (allowImplicitOffset && value is { Length: 19 } &&
            DateTime.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            date = new DateTimeOffset(local, TimeSpan.FromHours(8));
            return true;
        }
        return false;
    }

    private static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static bool TryClock(string? value, out int seconds)
    {
        if (value == "24:00:00")
        {
            seconds = DaySeconds;
            return true;
        }

        bool valid = TimeOnly.TryParseExact(value, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
        seconds = time.Hour * 3600 + time.Minute * 60 + time.Second;
        return valid;
    }

    private static bool TryDuration(string? value, out long seconds)
    {
        seconds = 0;
        if (value is null || value.Length > 64)
            return false;
        var match = DurationPattern.Match(value);
        if (!match.Success)
            return false;

        try
        {
            checked
            {
                seconds = Part("h") * 3600 + Part("m") * 60 + Part("s");
            }
            return seconds > 0;
        }
        catch (OverflowException)
        {
            return false;
        }

        long Part(string name) => match.Groups[name].Success
            ? long.Parse(match.Groups[name].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
    }
}
