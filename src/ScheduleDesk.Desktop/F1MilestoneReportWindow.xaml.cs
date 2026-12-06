using System.Windows;
using Microsoft.Win32;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;

namespace ScheduleDesk.Desktop;

public partial class F1MilestoneReportWindow : Window
{
    public F1MilestoneReportViewModel ViewModel { get; }

    public F1MilestoneReportWindow() : this(new F1MilestoneReportViewModel(new SqliteSnapshotHistoryReaderFactory())) { }

    public F1MilestoneReportWindow(F1MilestoneReportViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;
    }

    private async void OnChooseDatabase(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择已有的ScheduleDesk SQLite快照数据库（只读）",
            Filter = "SQLite数据库 (*.sqlite;*.sqlite3;*.db)|*.sqlite;*.sqlite3;*.db|所有文件 (*.*)|*.*",
            DefaultExt = ".sqlite3",
            CheckFileExists = true,
            CheckPathExists = true,
            ValidateNames = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        await ViewModel.OpenDatabaseAsync(dialog.FileName);
    }

    private async void OnLoadCanonicalJson(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择合成规范 F1 JSON 文件（只读）",
            Filter = "JSON文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            DefaultExt = ".json",
            CheckFileExists = true,
            CheckPathExists = true,
            ValidateNames = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        await ViewModel.LoadCanonicalJsonAsync(dialog.FileName);
    }

    private void OnRunReport(object sender, RoutedEventArgs e) => ViewModel.RunReport();
}
