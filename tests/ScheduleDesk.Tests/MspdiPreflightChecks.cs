using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScheduleDesk.Application.Mspdi;
using ScheduleDesk.Desktop;

internal static class MspdiPreflightChecks
{
    private const string Ns = "http://schemas.microsoft.com/project";

    public static void Run(MainWindow main, string output, Action<bool, string> check, Action pump,
        Action<Window, string> capture)
    {
        var priorContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string root = Path.Combine(Path.GetTempPath(), "ScheduleDesk-Mspdi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var reader = new MspdiXmlPreflightReader();
        string asset = Path.Combine(AppContext.BaseDirectory, "Assets", "Mspdi", "synthetic-basic-mspdi.xml");
        string beforeHash = Hash(File.ReadAllBytes(asset));
        try
        {
            check(main.FindName("OpenMspdiPreflightButton") is Button, "Shell exposes separate MSPDI preflight entry");
            check(main.ViewModel.Current.Key == "dashboard", "Default Mock workspace remains the project dashboard");
            var window = main.OpenMspdiPreflight();
            window.Show(); pump();
            check(window.Title.Contains("只读", StringComparison.Ordinal) && window.Title.Contains("Synthetic/Test", StringComparison.Ordinal), "Independent WPF window is marked read-only and Synthetic/Test");
            check(window.FindName("ChooseMspdiFileButton") is Button && window.FindName("TaskGrid") is DataGrid, "Window exposes file picker and virtualized WBS task table");
            window.WindowState = WindowState.Maximized; window.UpdateLayout(); pump();

            var exportButton = new Button { DataContext = window.ViewModel };
            exportButton.SetBinding(UIElement.IsEnabledProperty,
                new System.Windows.Data.Binding(nameof(MspdiPreflightViewModel.ExportDossierEnabled)));
            check(!exportButton.IsEnabled, "Export binding disabled before loading");
            var vmTask = window.LoadFileAsync(asset);
            check(!exportButton.IsEnabled, "Export binding disabled during parsing");
            WaitUntil(() => vmTask.IsCompleted, pump, "Basic WPF preview load timed out.");
            vmTask.GetAwaiter().GetResult();
            pump();
            check(exportButton.IsEnabled, "Export binding re-enables after parsing");
            var basic = window.ViewModel.Result ?? throw new Exception("Basic preview result missing.");
            check(basic.ParseSucceeded && basic.StructurePreviewable && !basic.CanMapToApprovedA2Request, "Basic synthetic file parses and previews but is not CPM/A2 ready");
            check(basic.ProjectNameRaw == "Synthetic Build - PREVIEW ONLY" && basic.Tasks.Count == 4, "Project name and four source task records preserved");
            var task2 = basic.Tasks.Single(x => x.SourceUidRaw == "2");
            check(task2.SourceIdRaw == "2" && task2.OutlineNumberRaw == "1.1" && task2.OutlineLevelRaw == "2" && task2.NameRaw == "桩基础施工", "Source UID, source ID, WBS and task name preserved");
            check(task2.StartRaw == "2026-11-02T08:00:00" && task2.FinishRaw == "2026-11-06T17:00:00" && task2.DurationRaw == "PT40H0M0S", "Start, Finish and Duration lexical values preserved");
            var task3 = basic.Tasks.Single(x => x.SourceUidRaw == "3");
            var link = task3.Predecessors.Single();
            check(link.PredecessorUidRaw == "2" && link.TypeRaw == "1" && link.TypeLabel?.StartsWith("Finish-to-Start", StringComparison.Ordinal) == true && link.LinkLagRaw == "0" && link.CrossProjectRaw == "0", "Direct predecessor raw enum and lag fields preserved without CPM conversion");
            check(basic.Calendars.Single().UidRaw == "1" && basic.Calendars.Single().DefinitionXml.Contains("Synthetic Standard", StringComparison.Ordinal), "Calendar source definition retained");
            check(basic.Diagnostics.Any(x => x.RuleId == "MSPDI-TIME-UNIT-UNMAPPED") && !basic.CanMapToApprovedA2Request, "Unknown unit/time semantics remain explicit and A2 mapping disabled");
            check(beforeHash == basic.SourceSha256 && beforeHash == Hash(File.ReadAllBytes(asset)), "Source SHA-256 matches and the fixture bytes are unchanged after preflight");
            check(window.ViewModel.SelectedTask?.SourceUidRaw == "2", "A CPM-activity-shaped source row is preselected in WPF preview without semantic conversion");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "synthetic-basic-diagnostics.json"), JsonSerializer.Serialize(basic.Diagnostics, new JsonSerializerOptions { WriteIndented = true }));
            capture(window, Path.Combine(output, "mspdi-preflight-maximized.png"));
            window.Close(); pump();

            string duplicate = Asset("synthetic-duplicate-uid.xml");
            var duplicateResult = Read(reader, duplicate, pump);
            check(Has(duplicateResult, "MSPDI-TASK-UID-DUPLICATE", MspdiDiagnosticSeverity.Blocking), "Duplicate Source UID is blocking");
            check(duplicateResult.StructurePreviewable && !duplicateResult.CanMapToApprovedA2Request, "Duplicate identity blocks mapping while raw rows remain previewable");

            string unsupported = Asset("synthetic-unsupported-link.xml");
            var unsupportedResult = Read(reader, unsupported, pump);
            check(Has(unsupportedResult, "MSPDI-LINK-TYPE-UNSUPPORTED", MspdiDiagnosticSeverity.Blocking) && unsupportedResult.Tasks[1].Predecessors[0].TypeRaw == "999" && unsupportedResult.StructurePreviewable && !unsupportedResult.CanMapToApprovedA2Request, "Unknown relation type is retained and blocks mapping while raw structure remains previewable");

            var missingUid = Read(reader, Write(root, "missing-uid.xml", Project(Task("", "1", "Missing UID", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H"))), pump);
            check(Has(missingUid, "MSPDI-TASK-UID-MISSING", MspdiDiagnosticSeverity.Blocking), "Missing task UID is blocking");

            var dangling = Read(reader, Write(root, "dangling.xml", Project(Task("1", "1", "A", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") + Task("2", "2", "B", "1", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H", "<PredecessorLink><PredecessorUID>77</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag><LagFormat>7</LagFormat></PredecessorLink>"))), pump);
            check(Has(dangling, "MSPDI-LINK-DANGLING", MspdiDiagnosticSeverity.Blocking), "Dangling predecessor UID is blocking");

            var cycle = Read(reader, Write(root, "cycle.xml", Project(Task("1", "1", "A", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H", "<PredecessorLink><PredecessorUID>2</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>") + Task("2", "2", "B", "1", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H", "<PredecessorLink><PredecessorUID>1</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>"))), pump);
            check(Has(cycle, "MSPDI-LINK-CYCLE", MspdiDiagnosticSeverity.Blocking), "Confirmed predecessor cycle is blocking");

            var invalidDate = Read(reader, Write(root, "bad-date.xml", Project(Task("1", "1", "Bad Date", "1", "tomorrow-ish", "2026-01-01T09:00:00", "PT1H"))), pump);
            check(Has(invalidDate, "MSPDI-DATE-INVALID", MspdiDiagnosticSeverity.Blocking) && invalidDate.Tasks[0].StartRaw == "tomorrow-ish", "Invalid date is blocking while preserving source text");

            var invalidDuration = Read(reader, Write(root, "bad-duration.xml", Project(Task("1", "1", "Bad Duration", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "forty hours"))), pump);
            check(Has(invalidDuration, "MSPDI-DURATION-INVALID", MspdiDiagnosticSeverity.Blocking), "Invalid duration is blocking");

            var wrongNamespace = Read(reader, Write(root, "wrong-ns.xml", $"<Project xmlns=\"urn:wrong\"><Tasks>{Task("1", "1", "A", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H")}</Tasks></Project>"), pump);
            check(Has(wrongNamespace, "MSPDI-ROOT-NAMESPACE", MspdiDiagnosticSeverity.Blocking) && !wrongNamespace.ParseSucceeded, "Wrong MSPDI namespace is rejected");

            var malformed = Read(reader, Write(root, "malformed.xml", "<Project><Tasks>"), pump);
            check(Has(malformed, "MSPDI-XML-MALFORMED", MspdiDiagnosticSeverity.Blocking), "Malformed XML is a parse failure");
            string secret = Write(root, "xxe-secret.txt", "DO-NOT-EXPOSE-TEST-CANARY");
            var dtd = Read(reader, Write(root, "dtd-xxe.xml", $"<!DOCTYPE Project [<!ENTITY xxe SYSTEM \"{new Uri(secret).AbsoluteUri}\">]><Project xmlns=\"{Ns}\"><Name>&xxe;</Name></Project>"), pump);
            check(!dtd.ParseSucceeded && dtd.Diagnostics.Any(x => x.RuleId.StartsWith("MSPDI-XML-DTD", StringComparison.Ordinal)) && dtd.ProjectNameRaw is null, "DTD and XXE are prohibited and external content is not exposed");

            var wrongRoot = Read(reader, Write(root, "empty.xml", $"<Project xmlns=\"{Ns}\"><Name>Empty</Name></Project>"), pump);
            check(Has(wrongRoot, "MSPDI-TASKS-EMPTY", MspdiDiagnosticSeverity.Blocking), "Empty task collection is blocking");
            var missingTasks = Read(reader, Write(root, "no-tasks.xml", $"<Project xmlns=\"{Ns}\"><Name>No tasks</Name><Tasks></Tasks></Project>"), pump);
            check(Has(missingTasks, "MSPDI-TASKS-EMPTY", MspdiDiagnosticSeverity.Blocking), "No Task elements is blocking");

            var tooLarge = new MspdiXmlPreflightReader(new MspdiPreflightOptions(MaxFileBytes: 64));
            var oversized = Read(tooLarge, Write(root, "large.xml", Project(Task("1", "1", new string('X', 100), "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H"))), pump);
            check(Has(oversized, "MSPDI-LIMIT-FILE-SIZE", MspdiDiagnosticSeverity.Blocking), "Oversized XML is rejected by file-size limit");
            var deepReader = new MspdiXmlPreflightReader(new MspdiPreflightOptions(MaxDepth: 4));
            var tooDeep = Read(deepReader, Write(root, "deep.xml", $"<Project xmlns=\"{Ns}\"><Tasks><Task><UID>1</UID><Nested><A><B>text</B></A></Nested></Task></Tasks></Project>"), pump);
            check(Has(tooDeep, "MSPDI-XML-LIMIT-EXCEEDED", MspdiDiagnosticSeverity.Blocking), "Excess XML depth is rejected before document materialization");

            string unsupportedMpp = Write(root, "fake.mpp", "not an mpp file");
            var mpp = Read(reader, unsupportedMpp, pump);
            check(!mpp.ParseSucceeded && Has(mpp, "MSPDI-FORMAT-UNSUPPORTED", MspdiDiagnosticSeverity.Blocking), "Binary .mpp is explicitly unsupported and never treated as XML");

            string unreadable = Path.Combine(root, "directory.xml"); Directory.CreateDirectory(unreadable);
            bool accessThrows = false;
            try { _ = Read(reader, unreadable, pump); }
            catch (MspdiPreflightException) { accessThrows = true; }
            check(accessThrows, "Existing but unreadable path is reported without creating or changing content");

            bool missingThrows = false;
            try { _ = Read(reader, Path.Combine(root, "missing.xml"), pump); }
            catch (MspdiPreflightException) { missingThrows = true; }
            check(missingThrows, "Missing or unreadable file is reported as an access error");

            var reorder = Read(reader, Write(root, "wbs-reordered.xml", Project(Task("1", "1", "A", "2", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") + Task("2", "2", "B", "1", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H"))), pump);
            check(reorder.Tasks[0].OutlineLevelRaw == "2" && reorder.Tasks[1].OutlineLevelRaw == "1", "WBS outline level is retained from source rather than row position");

            var raceReader = new DelayedReader();
            using (var raceVm = new MspdiPreflightViewModel(raceReader))
            {
                var slow = raceVm.LoadFileAsync("slow.xml");
                WaitUntil(() => raceReader.SlowRequested.Task.IsCompleted, pump, "Slow request was not started.");
                var fast = raceVm.LoadFileAsync("fast.xml");
                WaitUntil(() => raceReader.FastRequested.Task.IsCompleted, pump, "Fast request was not started.");
                raceReader.Fast.SetResult(Result("fast.xml"));
                WaitUntil(() => fast.IsCompleted, pump, "Fast request did not settle."); fast.GetAwaiter().GetResult();
                raceReader.Slow.SetResult(Result("slow.xml"));
                WaitUntil(() => slow.IsCompleted, pump, "Slow request did not settle."); slow.GetAwaiter().GetResult();
                check(raceVm.Result?.FileName == "fast.xml", "Late prior-file result cannot overwrite the newest selection");
            }

            var disposedReader = new DelayedReader();
            var disposedVm = new MspdiPreflightViewModel(disposedReader);
            var pending = disposedVm.LoadFileAsync("pending.xml");
            WaitUntil(() => disposedReader.SlowRequested.Task.IsCompleted, pump, "Pending request was not started.");
            disposedVm.Dispose(); disposedReader.Slow.SetResult(Result("pending.xml"));
            WaitUntil(() => pending.IsCompleted, pump, "Disposed request did not settle."); pending.GetAwaiter().GetResult();
            check(disposedVm.Result is null, "Closed/disposed view model rejects late async completion");

            MspdiMappingGateChecks.Run(main, output, check, pump, capture);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "Mspdi", name);
    private static bool Has(MspdiPreflightResult result, string code, MspdiDiagnosticSeverity severity) => result.Diagnostics.Any(x => x.RuleId == code && x.Severity == severity);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Write(string root, string file, string content) { string path = Path.Combine(root, file); File.WriteAllText(path, content, new UTF8Encoding(false)); return path; }
    private static string Project(string tasks) => $"<Project xmlns=\"{Ns}\"><Name>Synthetic test</Name><Calendars><Calendar><UID>1</UID><Name>Calendar</Name></Calendar></Calendars><Tasks>{tasks}</Tasks></Project>";
    private static string Task(string uid, string id, string name, string level, string start, string finish, string duration, string link = "") =>
        $"<Task><UID>{uid}</UID><ID>{id}</ID><Name>{System.Security.SecurityElement.Escape(name)}</Name><OutlineNumber>{id}</OutlineNumber><OutlineLevel>{level}</OutlineLevel><Summary>0</Summary><CalendarUID>1</CalendarUID><Start>{start}</Start><Finish>{finish}</Finish><Duration>{duration}</Duration>{link}</Task>";

    private static MspdiPreflightResult Read(IMspdiPreflightReader reader, string path, Action pump)
    {
        var task = reader.ReadAsync(path);
        WaitUntil(() => task.IsCompleted, pump, "MSPDI reader timed out: " + path);
        return task.GetAwaiter().GetResult();
    }

    private static void WaitUntil(Func<bool> done, Action pump, string error)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10)) { pump(); Thread.Sleep(5); }
        if (!done()) throw new TimeoutException(error);
        pump();
    }

    private static MspdiPreflightResult Result(string name) => new(name, 1, new string('a', 64), DateTimeOffset.UnixEpoch,
        "MS Project XML (MSPDI)", null, null, null, [], [], [], true, true, false);

    private sealed class DelayedReader : IMspdiPreflightReader
    {
        public TaskCompletionSource<MspdiPreflightResult> Slow { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MspdiPreflightResult> Fast { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> SlowRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> FastRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MspdiPreflightResult> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (path == "fast.xml") { FastRequested.TrySetResult(true); return Fast.Task; }
            SlowRequested.TrySetResult(true); return Slow.Task;
        }
    }
}
