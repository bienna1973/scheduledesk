using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ScheduleDesk.Application.ScheduleSnapshots;

/// <summary>Asynchronous selection model for browsing an existing SQLite snapshot file.</summary>
public sealed class SnapshotHistoryBrowserViewModel : INotifyPropertyChanged
{
    private readonly ISnapshotHistoryReaderFactory readerFactory;
    private string? databasePath;
    private string statusText = "请选择已有的SQLite快照文件。浏览器只读，不会创建或修改数据库。";
    private string databaseLabel = "未打开数据库";
    private string? errorText;
    private SnapshotBrowserProject? selectedProject;
    private SnapshotBrowserVersion? selectedVersion;
    private SnapshotBrowserRun? selectedRun;
    private SnapshotBrowserRunDetail? selectedRunDetail;
    private int busyCount;
    private long databaseGeneration, projectGeneration, versionGeneration, runGeneration;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<SnapshotBrowserProject> Projects { get; } = [];
    public ObservableCollection<SnapshotBrowserVersion> Versions { get; } = [];
    public ObservableCollection<SnapshotBrowserRun> Runs { get; } = [];

    public string StatusText { get => statusText; private set => Set(ref statusText, value); }
    public string DatabaseLabel { get => databaseLabel; private set => Set(ref databaseLabel, value); }
    public string? ErrorText { get => errorText; private set => Set(ref errorText, value); }
    public bool IsBusy { get => busyCount > 0; private set { busyCount = Math.Max(0, busyCount + (value ? 1 : -1)); OnPropertyChanged(); } }
    public string? ResultJson => selectedRunDetail?.ResultJson;
    public string? DiagnosticSummary => selectedRunDetail?.DiagnosticSummary;
    public string? IntegrityWarning => selectedRunDetail?.IntegrityWarning;
    public string? SelectedRunStateText => selectedRun is null ? "请选择一条计算记录。" :
        $"{selectedRun.Outcome}  ·  {selectedRun.StartedAtUtc:yyyy-MM-dd HH:mm:ss 'UTC'} 至 {selectedRun.CompletedAtUtc:HH:mm:ss 'UTC'}";
    public string? SelectedRunHashText => selectedRun is null ? null :
        $"Schema: {selectedRun.ResultSchemaVersion ?? "无Result"}\nInputHash: {selectedRun.InputHash ?? "无"}\nCoreOutputHash: {selectedRun.CoreOutputHash ?? "无"}";

    public SnapshotBrowserProject? SelectedProject
    {
        get => selectedProject;
        set
        {
            if (ReferenceEquals(selectedProject, value)) return;
            selectedProject = value; OnPropertyChanged();
            _ = LoadVersionsAsync(Interlocked.Read(ref databaseGeneration), value);
        }
    }

    public SnapshotBrowserVersion? SelectedVersion
    {
        get => selectedVersion;
        set
        {
            if (ReferenceEquals(selectedVersion, value)) return;
            selectedVersion = value; OnPropertyChanged();
            _ = LoadRunsAsync(Interlocked.Read(ref databaseGeneration), Interlocked.Read(ref projectGeneration), value);
        }
    }

    public SnapshotBrowserRun? SelectedRun
    {
        get => selectedRun;
        set
        {
            if (ReferenceEquals(selectedRun, value)) return;
            selectedRun = value; selectedRunDetail = null;
            OnPropertyChanged(); NotifyRunDetail();
            _ = LoadRunDetailAsync(Interlocked.Read(ref databaseGeneration), Interlocked.Read(ref projectGeneration),
                Interlocked.Read(ref versionGeneration), value);
        }
    }

    public SnapshotHistoryBrowserViewModel(ISnapshotHistoryReaderFactory readerFactory)
    {
        this.readerFactory = readerFactory ?? throw new ArgumentNullException(nameof(readerFactory));
        OpenFileCommand = new RelayCommand(p => _ = OpenDatabaseAsync(p as string));
    }

    public ICommand OpenFileCommand { get; }

    public async Task OpenDatabaseAsync(string? path)
    {
        long token = Interlocked.Increment(ref databaseGeneration);
        Interlocked.Increment(ref projectGeneration); Interlocked.Increment(ref versionGeneration); Interlocked.Increment(ref runGeneration);
        databasePath = null;
        ResetSelectionsAndCollections();
        ErrorText = null;
        if (string.IsNullOrWhiteSpace(path)) { StatusText = "未选择数据库文件。"; return; }
        databasePath = Path.GetFullPath(path);
        DatabaseLabel = databasePath;
        StatusText = "正在以只读方式检查数据库并读取工程列表…";
        IsBusy = true;
        try
        {
            var reader = readerFactory.OpenExistingReadOnly(databasePath);
            var projects = await Task.Run(reader.ListProjects);
            if (token != Interlocked.Read(ref databaseGeneration)) return;
            foreach (var item in projects) Projects.Add(item);
            if (projects.Count == 0)
                StatusText = "数据库已只读打开，但没有可浏览的Synthetic/Test工程记录。";
            else
            {
                StatusText = $"只读连接成功 · {projects.Count} 个Synthetic/Test工程";
                SelectedProject = Projects[0];
            }
        }
        catch (Exception ex)
        {
            if (token != Interlocked.Read(ref databaseGeneration)) return;
            databasePath = null; ResetSelectionsAndCollections();
            ErrorText = $"数据库读取失败：{ex.Message}";
            StatusText = "文件未加载。请确认这是可读取的ScheduleDesk SQLite数据库。";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadVersionsAsync(long dbToken, SnapshotBrowserProject? project)
    {
        long token = Interlocked.Increment(ref projectGeneration);
        Interlocked.Increment(ref versionGeneration); Interlocked.Increment(ref runGeneration);
        Clear(Versions); Clear(Runs); selectedVersion = null; selectedRun = null; selectedRunDetail = null;
        OnPropertyChanged(nameof(SelectedVersion)); OnPropertyChanged(nameof(SelectedRun)); NotifyRunDetail();
        if (project is null || databasePath is null) return;
        var path = databasePath; IsBusy = true;
        try
        {
            var versions = await Task.Run(() => readerFactory.OpenExistingReadOnly(path).ListVersions(project.ProjectId));
            if (!IsCurrent(dbToken, token) || selectedProject?.ProjectId != project.ProjectId) return;
            foreach (var item in versions) Versions.Add(item);
            StatusText = versions.Count == 0 ? "该工程尚无已提交计划版本。" : $"已读取 {versions.Count} 个不可变计划版本。";
            if (versions.Count > 0) SelectedVersion = Versions[0];
        }
        catch (Exception ex) { if (IsCurrent(dbToken, token)) SetReadError(ex); }
        finally { IsBusy = false; }
    }

    private async Task LoadRunsAsync(long dbToken, long projectToken, SnapshotBrowserVersion? version)
    {
        long token = Interlocked.Increment(ref versionGeneration);
        Interlocked.Increment(ref runGeneration); Clear(Runs); selectedRun = null; selectedRunDetail = null;
        OnPropertyChanged(nameof(SelectedRun)); NotifyRunDetail();
        if (version is null || databasePath is null) return;
        var path = databasePath; IsBusy = true;
        try
        {
            var runs = await Task.Run(() => readerFactory.OpenExistingReadOnly(path).ListRuns(version.ProjectId, version.ScheduleVersionId));
            if (!IsCurrent(dbToken, projectToken) || token != Interlocked.Read(ref versionGeneration) ||
                selectedVersion?.ScheduleVersionId != version.ScheduleVersionId) return;
            foreach (var item in runs) Runs.Add(item);
            StatusText = runs.Count == 0 ? "该计划版本尚无计算运行记录。" : $"已读取 {runs.Count} 条不可变计算运行记录。";
            if (runs.Count > 0) SelectedRun = Runs[0];
        }
        catch (Exception ex) { if (IsCurrent(dbToken, projectToken) && token == Interlocked.Read(ref versionGeneration)) SetReadError(ex); }
        finally { IsBusy = false; }
    }

    private async Task LoadRunDetailAsync(long dbToken, long projectToken, long versionToken, SnapshotBrowserRun? run)
    {
        long token = Interlocked.Increment(ref runGeneration);
        if (run is null || databasePath is null) return;
        var path = databasePath; IsBusy = true;
        try
        {
            var detail = await Task.Run(() => readerFactory.OpenExistingReadOnly(path)
                .ReadRun(run.ProjectId, run.ScheduleVersionId, run.RunId));
            if (!IsCurrent(dbToken, projectToken) || versionToken != Interlocked.Read(ref versionGeneration) ||
                token != Interlocked.Read(ref runGeneration) || selectedRun?.RunId != run.RunId) return;
            selectedRunDetail = detail;
            NotifyRunDetail();
        }
        catch (Exception ex)
        {
            if (IsCurrent(dbToken, projectToken) && versionToken == Interlocked.Read(ref versionGeneration) && token == Interlocked.Read(ref runGeneration)) SetReadError(ex);
        }
        finally { IsBusy = false; }
    }

    private bool IsCurrent(long dbToken, long projectToken) => dbToken == Interlocked.Read(ref databaseGeneration) && projectToken == Interlocked.Read(ref projectGeneration);
    private void SetReadError(Exception ex) { ErrorText = $"读取失败：{ex.Message}"; StatusText = "当前选择未能完整读取；请检查数据库文件及其版本。"; }
    private void ResetSelectionsAndCollections()
    {
        Clear(Projects); Clear(Versions); Clear(Runs);
        selectedProject = null; selectedVersion = null; selectedRun = null; selectedRunDetail = null;
        OnPropertyChanged(nameof(SelectedProject)); OnPropertyChanged(nameof(SelectedVersion)); OnPropertyChanged(nameof(SelectedRun)); NotifyRunDetail();
    }
    private static void Clear<T>(ObservableCollection<T> items) => items.Clear();
    private void NotifyRunDetail()
    {
        OnPropertyChanged(nameof(SelectedRunDetail)); OnPropertyChanged(nameof(ResultJson)); OnPropertyChanged(nameof(DiagnosticSummary));
        OnPropertyChanged(nameof(IntegrityWarning)); OnPropertyChanged(nameof(SelectedRunStateText)); OnPropertyChanged(nameof(SelectedRunHashText));
    }
    public SnapshotBrowserRunDetail? SelectedRunDetail => selectedRunDetail;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return; field = value; OnPropertyChanged(name); }
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
