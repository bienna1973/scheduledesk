using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScheduleDesk.Application;
namespace ScheduleDesk.Desktop.Dashboard;
public partial class ExpandedChartDialog:UserControl {
    public ExpandedChartDialog(){InitializeComponent();}
    private void OnViewportChanged(object sender,SizeChangedEventArgs e)=>ExpandedChartHost.Height=Math.Clamp(ActualHeight*.56,320,560);
    private void OnClose(object sender,RoutedEventArgs e)=>(DataContext as DashboardViewModel)?.Close();
    private void OnBackdrop(object sender,MouseButtonEventArgs e){if(ReferenceEquals(e.OriginalSource,Backdrop))(DataContext as DashboardViewModel)?.Close();}
    public void FocusCloseButton()=>CloseButton.Focus();
}

