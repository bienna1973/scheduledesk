using System.Windows;
using Microsoft.Win32;
using ScheduleDesk.Application.Mspdi;

namespace ScheduleDesk.Desktop;

public partial class MspdiPreflightWindow : Window
{
    public MspdiPreflightViewModel ViewModel { get; }

    public MspdiPreflightWindow() : this(new MspdiPreflightViewModel()) { }

    public MspdiPreflightWindow(MspdiPreflightViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;
        Closed += (_, _) => ViewModel.Dispose();
    }

    public Task LoadFileAsync(string path) => ViewModel.LoadFileAsync(path);

    private async void OnChooseFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择已存在的MS Project XML文件",
            Filter = "MS Project XML (*.xml)|*.xml|二进制Microsoft Project (*.mpp，不支持)|*.mpp|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            CheckPathExists = true,
            ValidateNames = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true) await ViewModel.LoadFileAsync(dialog.FileName);
    }

    private async void OnExportDossier(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出只读决策案卷草案",
            Filter = "JSON 决策案卷 (*.json)|*.json",
            AddExtension = true,
            DefaultExt = ".json",
            FileName = "MSPDI-Decision-Dossier.json",
            OverwritePrompt = true,
            CheckPathExists = true,
            ValidateNames = true
        };
        if (dialog.ShowDialog(this) != true) return;
        await ViewModel.ExportDecisionDossierAsync(dialog.FileName);
    }
}
