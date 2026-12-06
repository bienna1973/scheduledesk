using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ScheduleDesk.Application.Mspdi;

public sealed class MspdiPreflightViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IMspdiPreflightReader reader;
    private readonly Func<string, MspdiPreflightResult, CancellationToken, Task> dossierWriter;
    private CancellationTokenSource? activeRequest;
    private long generation;
    private bool disposed;
    private bool isBusy;
    private string statusText = "选择已有的MS Project XML（.xml）进行只读预检。";
    private string? errorText;
    private MspdiPreflightResult? result;
    private MspdiTask? selectedTask;
    private string mappingRuleFilter = "";
    private string mappingUidFilter = "";
    private string mappingPathFilter = "";
    private string mappingStatusFilter = "全部";
    private int exportInProgress;
    private CancellationTokenSource? exportCancellation;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string StatusText { get => statusText; private set => Set(ref statusText, value); }
    public string? ErrorText { get => errorText; private set => Set(ref errorText, value); }
    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (Set(ref isBusy, value))
                OnPropertyChanged(nameof(ExportDossierEnabled));
        }
    }
    public MspdiPreflightResult? Result { get => result; private set { if (Set(ref result, value)) { OnPropertyChanged(nameof(OverviewText)); OnPropertyChanged(nameof(FileIdentityText)); OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(MappingStatusText)); OnPropertyChanged(nameof(MappingCountsText)); OnPropertyChanged(nameof(FilteredMappingFindings)); OnPropertyChanged(nameof(OverallGateText)); OnPropertyChanged(nameof(ExportDossierEnabled)); } } }
    public MspdiTask? SelectedTask { get => selectedTask; set { if (Set(ref selectedTask, value)) { OnPropertyChanged(nameof(SelectedTaskLinks)); OnPropertyChanged(nameof(SelectedTaskDiagnostics)); OnPropertyChanged(nameof(SelectedTaskCalendarText)); } } }
    public IEnumerable<MspdiPredecessorLink> SelectedTaskLinks => SelectedTask?.Predecessors ?? [];
    public IEnumerable<MspdiDiagnostic> SelectedTaskDiagnostics => Result?.Diagnostics.Where(x => x.SourceTaskUid == SelectedTask?.SourceUidRaw || x.SourceTaskUid is null) ?? [];
    public ObservableCollection<string> MappingStatusOptions { get; } = ["全部", "MappingBlocked", "MappingNeedsDecision", "CandidateOnly"];
    public string MappingRuleFilter { get => mappingRuleFilter; set { if (Set(ref mappingRuleFilter, value ?? "")) OnPropertyChanged(nameof(FilteredMappingFindings)); } }
    public string MappingUidFilter { get => mappingUidFilter; set { if (Set(ref mappingUidFilter, value ?? "")) OnPropertyChanged(nameof(FilteredMappingFindings)); } }
    public string MappingPathFilter { get => mappingPathFilter; set { if (Set(ref mappingPathFilter, value ?? "")) OnPropertyChanged(nameof(FilteredMappingFindings)); } }
    public string MappingStatusFilter { get => mappingStatusFilter; set { if (Set(ref mappingStatusFilter, value ?? "全部")) OnPropertyChanged(nameof(FilteredMappingFindings)); } }
    public IEnumerable<MspdiMappingFinding> FilteredMappingFindings => (Result?.MappingAnalysis.Findings ?? [])
        .Where(x => MappingStatusFilter == "全部" || x.Status.ToString() == MappingStatusFilter)
        .Where(x => Contains(x.RuleId, MappingRuleFilter))
        .Where(x => Contains(x.SourceTaskUid, MappingUidFilter))
        .Where(x => Contains(x.FieldPath, MappingPathFilter));
    public string SelectedTaskCalendarText => SelectedTask is null ? "选择任务查看其源字段。" :
        $"CalendarUID 原值：{SelectedTask.CalendarUidRaw ?? "未提供"}（本轮不解析为CPM工作日历）";
    public string OverviewText => Result is null ? "尚未预检文件。" :
        $"{Result.PreviewState} · {Result.Tasks.Count} 个任务 · {Result.Calendars.Count} 个日历 · 阻断 {Result.BlockingCount} · 警告 {Result.WarningCount}";
    public string MappingStatusText => Result is null ? "尚未分析" : Result.MappingAnalysis.SourceStatus == MspdiSourceStatus.SourceParseFailed
        ? "SourceParseFailed · 源数据不可预览"
        : $"SourcePreviewable · {Result.MappingAnalysis.MappingStatus?.ToChinese() ?? "状态未知"} · CanMapToApprovedA2Request=false";
    public string MappingCountsText => Result is null ? "映射阻断 0 · 待决 0 · 候选 0" :
        $"映射阻断 {Result.MappingAnalysis.MappingBlockedCount} · 待决 {Result.MappingAnalysis.MappingNeedsDecisionCount} · 候选 {Result.MappingAnalysis.CandidateOnlyCount}";
    public string OverallGateText => Result is null ? "整体门禁：尚未预检" :
        $"整体门禁：{Result.OverallGate.Status} · 源阻断 {Result.OverallGate.SourceBlockingCount} · 映射阻断 {Result.OverallGate.MappingBlockingCount} · 源警告 {Result.OverallGate.SourceWarningCount} · 未授权生成A2 Request";
    public bool ExportDossierEnabled => Result is not null && !IsBusy && Volatile.Read(ref exportInProgress) == 0;
    public string FileIdentityText => Result is null ? "" : $"{Result.FileName}  ·  {Result.FileLength:N0} bytes  ·  SHA-256 {Result.SourceSha256}";
    public string StateText => Result is null ? "导入预检 / Synthetic或外部源 / 未提交 / 不是V0 / 未计算" :
        $"导入预检 · {Result.SourceFormat} · 未提交 · 不是V0 · 未计算 · {Result.A2State}";
    public ICommand LoadFileCommand { get; }
    public async Task ExportDecisionDossierAsync(string? outputPath, CancellationToken cancellationToken = default)
    {
        var captured = Result;
        if (captured is null || IsBusy || string.IsNullOrWhiteSpace(outputPath) || Interlocked.CompareExchange(ref exportInProgress, 1, 0) != 0) return;
        exportCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ErrorText = null; // A later successful retry must not retain a stale error.
        StatusText = "正在生成只读决策案卷草案…";
        OnPropertyChanged(nameof(ExportDossierEnabled));
        try
        {
            await dossierWriter(outputPath, captured, exportCancellation.Token);
            if (ReferenceEquals(Result, captured)) StatusText = "决策案卷草案已导出；全部条目为 Unreviewed，Approved=false，Executable=false。";
        }
        catch (OperationCanceledException) { StatusText = "案卷导出已取消。"; }
        catch (Exception ex) { ErrorText = $"案卷未导出：{ex.GetType().Name}: {ex.Message}"; }
        finally
        {
            Interlocked.Exchange(ref exportInProgress, 0);
            exportCancellation.Dispose(); exportCancellation = null;
            OnPropertyChanged(nameof(ExportDossierEnabled));
        }
    }

    public void CancelDecisionDossierExport()
    {
        exportCancellation?.Cancel();
    }

    public MspdiPreflightViewModel(IMspdiPreflightReader? reader = null,
        Func<string, MspdiPreflightResult, CancellationToken, Task>? dossierWriter = null)
    {
        this.reader = reader ?? new MspdiXmlPreflightReader();
        this.dossierWriter = dossierWriter ?? MspdiDecisionDossierWriter.WriteNewAsync;
        LoadFileCommand = new RelayCommand(path => _ = LoadFileAsync(path as string));
    }

    public async Task LoadFileAsync(string? path)
    {
        if (disposed) return;
        if (Volatile.Read(ref exportInProgress) != 0) return;
        long token = Interlocked.Increment(ref generation);
        activeRequest?.Cancel(); activeRequest?.Dispose();
        activeRequest = new CancellationTokenSource();
        var cancellationToken = activeRequest.Token;
        Result = null; SelectedTask = null; ErrorText = null;
        if (string.IsNullOrWhiteSpace(path)) { StatusText = "未选择文件。"; IsBusy = false; return; }
        StatusText = "正在后台只读检查XML结构与源字段…"; IsBusy = true;
        try
        {
            var parsed = await Task.Run(async () =>
            {
                var loaded = await reader.ReadAsync(path, cancellationToken);
                loaded.PrecomputeMappingAnalysis(cancellationToken);
                return loaded;
            }, cancellationToken);
            if (!IsCurrent(token)) return;
            Result = parsed;
            SelectedTask = parsed.Tasks.FirstOrDefault(x => x.SummaryRaw == "0") ?? parsed.Tasks.FirstOrDefault();
            StatusText = parsed.ParseSucceeded
                ? $"只读预检完成 · {parsed.PreviewState} · 解析成功不代表CPM可计算或已获批映射。"
                : "预检已停止 · 文件不可安全解析；没有写入工程或数据库。";
        }
        catch (OperationCanceledException) { if (IsCurrent(token)) StatusText = "本次预检已取消。"; }
        catch (Exception ex)
        {
            if (!IsCurrent(token)) return;
            ErrorText = ex is MspdiPreflightException ? ex.Message : $"预检失败：{ex.GetType().Name}: {ex.Message}";
            StatusText = "文件未加载；没有写入工程或数据库。";
        }
        finally { if (IsCurrent(token)) IsBusy = false; }
    }

    public void Dispose()
    {
        disposed = true; Interlocked.Increment(ref generation);
        activeRequest?.Cancel(); activeRequest?.Dispose(); activeRequest = null;
        exportCancellation?.Cancel(); exportCancellation?.Dispose(); exportCancellation = null;
    }

    private bool IsCurrent(long token) => !disposed && token == Interlocked.Read(ref generation);
    private static bool Contains(string? value, string filter) => string.IsNullOrWhiteSpace(filter) ||
        (value?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false);
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; OnPropertyChanged(propertyName); return true;
    }
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new(propertyName));
}
