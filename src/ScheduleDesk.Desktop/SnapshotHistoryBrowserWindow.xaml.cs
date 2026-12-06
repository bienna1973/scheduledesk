using System.Windows;
using Microsoft.Win32;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;

namespace ScheduleDesk.Desktop;

public partial class SnapshotHistoryBrowserWindow : Window
{
    public SnapshotHistoryBrowserViewModel ViewModel { get; }

    public SnapshotHistoryBrowserWindow() : this(new SnapshotHistoryBrowserViewModel(new SqliteSnapshotHistoryReaderFactory())) { }

    public SnapshotHistoryBrowserWindow(SnapshotHistoryBrowserViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;
    }

    private async void OnChooseDatabase(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择已有的ScheduleDesk SQLite快照数据库",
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
}
