using System.Windows;
using ScheduleDesk.Application.CpmDemo;

namespace ScheduleDesk.Desktop;

public partial class CpmDemoWindow : Window
{
    public CpmDemoViewModel ViewModel { get; }

    public CpmDemoWindow(string? caseId = null) : this(new FrozenGoldenCpmDemoService(), caseId) { }

    public CpmDemoWindow(ICpmDemoService service, string? caseId = null)
    {
        InitializeComponent();
        ViewModel = new CpmDemoViewModel(service);
        DataContext = ViewModel;
        if (caseId is not null) ViewModel.SelectedCase = ViewModel.Cases.SingleOrDefault(x => x.Id == caseId);
    }
}
