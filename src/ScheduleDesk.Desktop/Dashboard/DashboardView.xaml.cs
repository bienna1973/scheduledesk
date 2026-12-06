using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScheduleDesk.Application;
namespace ScheduleDesk.Desktop.Dashboard;
public partial class DashboardView:UserControl {
    private ScrollViewer? viewport;
    public DashboardView(){InitializeComponent();Loaded+=OnLoaded;Unloaded+=OnUnloaded;}
    private void OnLoaded(object sender,RoutedEventArgs e) {
        DependencyObject? ancestor=VisualTreeHelper.GetParent(this);
        while(ancestor!=null && ancestor is not ScrollViewer)ancestor=VisualTreeHelper.GetParent(ancestor);
        viewport=ancestor as ScrollViewer;
        if(viewport!=null)viewport.SizeChanged+=OnViewportChanged;
        UpdateLayoutBudget();
    }
    private void OnUnloaded(object sender,RoutedEventArgs e){if(viewport!=null)viewport.SizeChanged-=OnViewportChanged;viewport=null;}
    private void OnViewportChanged(object sender,SizeChangedEventArgs e)=>UpdateLayoutBudget();
    private void UpdateLayoutBudget() {
        if(viewport is null)return;
        double available=viewport.ActualHeight;
        Hero.MinHeight=Math.Clamp(available*.30,(double)FindResource("DashboardHeroMinHeight"),(double)FindResource("DashboardHeroMaxHeight"));
        ChartsGrid.Height=Math.Clamp(available*.88,(double)FindResource("DashboardChartsMinHeight"),(double)FindResource("DashboardChartsMaxHeight"));
        bool compact=ActualWidth<570;
        if(compact)ChartsGrid.Height*=1.8;
        TrendPanel.Height=compact?ChartsGrid.Height/1.8:double.NaN;
        SideCharts.Height=compact?ChartsGrid.Height-TrendPanel.Height:double.NaN;
    }
    private void OnExpand(object sender,RoutedEventArgs e){
        if(sender is Button button && Enum.TryParse<DashboardChartKind>((string)button.Tag,out var kind) && Window.GetWindow(this) is MainWindow shell)
            shell.OpenChart(kind,button);
    }
    private void OnNavigate(object sender,RoutedEventArgs e){
        if(sender is Button button && Window.GetWindow(this) is MainWindow shell)
            shell.ViewModel.Navigate(shell.ViewModel.Workspaces.Single(x=>x.Key==(string)button.Tag));
    }
    private void OnSizeChanged(object sender,SizeChangedEventArgs e){
        bool compact=ActualWidth<570;
        TrendColumn.Width=new(1.7,GridUnitType.Star);SideColumn.Width=compact?new(0):new(1,GridUnitType.Star);
        Grid.SetColumn(SideCharts,compact?0:1);Grid.SetRow(SideCharts,compact?1:0);
        TrendPanel.Margin=compact?new(0,0,0,8):new(0,0,8,0);
        Grid.SetColumn(DecisionPanel,compact?0:1);Grid.SetRow(DecisionPanel,compact?1:0);
        Grid.SetColumnSpan(MilestonePanel,compact?2:1);Grid.SetColumnSpan(DecisionPanel,compact?2:1);
        MilestonePanel.Margin=compact?new(0,0,0,8):new(0,0,8,0);
        HeroInformation.SetValue(Grid.ColumnSpanProperty,compact?2:1);
        Grid.SetRowSpan(HeroInformation,compact?1:2);
        Grid.SetRow(ContractPanel,compact?1:0);Grid.SetRowSpan(ContractPanel,compact?1:2);
        Grid.SetColumn(ContractPanel,compact?0:2);Grid.SetColumnSpan(ContractPanel,compact?3:1);
        ContractPanel.HorizontalAlignment=HorizontalAlignment.Right;
        HeroInformation.Margin=compact?new(0,0,0,10):new(0,0,12,0);
        BuildingIllustration.Opacity=compact?.6:1;
        Grid.SetRow(BuildingIllustration,compact?1:0);Grid.SetRowSpan(BuildingIllustration,compact?1:2);
        Grid.SetColumn(BuildingIllustration,compact?0:1);
        UpdateLayoutBudget();
    }
}

