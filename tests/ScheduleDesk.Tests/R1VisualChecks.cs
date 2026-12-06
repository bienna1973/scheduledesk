using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Dashboard;
internal static class R1VisualChecks {
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
    private sealed record Baseline(int Width,int Height,double Dpi,double PlotHeightDip,double RiskBarHeightDip);
    public static void Run(MainWindow window,string output,Action<bool,string> check,Action pump,Action<Window,string> capture,bool compareScreenshots=true) {
        var metrics=new List<object>();
        var baseline=MeasurePreviousRelease(check);
        File.WriteAllText(Path.Combine(output,"baseline-native-metrics.json"),JsonSerializer.Serialize(baseline,new JsonSerializerOptions{WriteIndented=true}));
        var page=(DashboardView)window.FindName("DashboardPage");
        var scroll=(ScrollViewer)window.FindName("PageScroll");var zoom=(ComboBox)window.FindName("ZoomPicker");var nav=(ListBox)window.FindName("WorkspaceNav");
        var chart=(ProgressTrendChart)page.FindName("TrendChart");var risk=(RiskOverviewView)page.FindName("RiskChart");
        var hero=(Border)page.FindName("Hero");var charts=(Grid)page.FindName("ChartsGrid");
        foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)}) {
            var dpi=VisualTreeHelper.GetDpi(window);window.Width=size.Item1/dpi.DpiScaleX;window.Height=size.Item2/dpi.DpiScaleY;
            foreach(var scale in new[]{1d,.8,1.25}) {
                zoom.SelectedIndex=scale==.8?0:scale==1?1:2;nav.SelectedIndex=0;scroll.ScrollToTop();pump();
                check(hero.ActualHeight>=100,"R1 hero has real architectural space");
                check(chart.EffectivePlotHeight>=180,"R1 main plot has usable height");
                check(risk.EffectiveRiskBarHeight>=35,"R1 risk graph no longer thin strips");
                check(scroll.ExtentWidth<=scroll.ViewportWidth+.5,"R1 no horizontal overflow");
                if(scale==1) {
                    var before=baseline.Single(x=>x.Width==size.Item1);
                    check(chart.EffectivePlotHeight>=before.PlotHeightDip*1.5,"R1 main plot grows >=50% from measured original HWND");
                    check(risk.EffectiveRiskBarHeight>=before.RiskBarHeightDip*3,"R1 risk bar height grows >=3x from original HWND");
                }
                metrics.Add(new{Width=size.Item1,Height=size.Item2,ApplicationScale=scale,WindowsDpi=dpi.PixelsPerInchX,ViewportHeight=scroll.ViewportHeight,HeroHeight=hero.ActualHeight,ChartPanelHeight=charts.ActualHeight,PlotHeight=chart.EffectivePlotHeight,RiskBarHeight=risk.EffectiveRiskBarHeight});
                var panel=(Border)page.FindName("TrendPanel");panel.BringIntoView();pump();
                check(chart.ActualHeight>=chart.EffectivePlotHeight,"R1 effective plot inside its real chart control");
                capture(window,Path.Combine(output,$"focused-charts-{size.Item1}x{size.Item2}-zoom{scale*100:0}.png"));
                if(scale==1) {
                    scroll.ScrollToBottom();pump();
                    var details=(Grid)page.FindName("DetailsGrid");
                    var bounds=details.TransformToAncestor(scroll).TransformBounds(new Rect(details.RenderSize));
                    double gap=scroll.ActualHeight-bounds.Bottom;
                    check(gap<=40,"R1 bottom space follows content, no reserved empty block");
                    capture(window,Path.Combine(output,$"details-{size.Item1}x{size.Item2}.png"));
                }
            }
        }
        // Exercise a transient very short chart, including current-value callout.
        var shortChart=new ProgressTrendChart{Model=window.ViewModel.Dashboard,Width=250,Height=42};
        shortChart.Measure(new(250,42));shortChart.Arrange(new(0,0,250,42));
        var image=new RenderTargetBitmap(250,42,96,96,PixelFormats.Pbgra32);image.Render(shortChart);
        check(true,"R1 short resize frame cannot throw inverted Clamp bounds");
        File.WriteAllText(Path.Combine(output,"layout-metrics.json"),JsonSerializer.Serialize(metrics,new JsonSerializerOptions{WriteIndented=true}));
        if(compareScreenshots) {
            var known=Path.GetFullPath("design/previews/01_工业项目指挥中心.png");
            Compare(known,Path.Combine(output,"dashboard-1600x900-zoom100.png"),Path.Combine(output,"comparison-frozen-vs-R1.png"),
                "UX-1.2-FROZEN / 设计参考","UI-02-R1 / 真实WPF · 1600×900 · 150%DPI",
                ["① Hero：照片建筑 / 170px","② KPI：原型示意指标","③ 主图：日期/曲线设计参考","④ 下方：原型在同像素画布可见更多清单"],
                ["① Hero：原创实体钢构 / 屋面、主梁、纵深","② KPI：原口径不变；最高风险单独强调","③ 主图：实际绘图区增加；完整图见 focused-charts","④ 页面：自然纵向滚动；未用缩字/负边距挤首屏"]);
            Compare(Path.GetFullPath("artifacts/verification/ui02-r1/before/dashboard-1600x900-zoom100.png"),
                Path.Combine(output,"dashboard-1600x900-zoom100.png"),Path.Combine(output,"comparison-before-vs-R1.png"),
                "UI-02 / 整改前真实WPF","UI-02-R1 / 整改后真实WPF",
                ["① Hero：薄、低对比线稿","② KPI：风险与其他数据同权重","③ 主图：绘图区浅，风险柱短","④ 更多信息不靠固定空白占位"],
                ["① 屋面/主梁/框架实体表现、预测提醒","② Mock数值和交互保持，风险优先突出","③ 图表可滚动完整查看；见测量JSON","④ 卡片随内容和视口展开，无大块保留空白"]);
        }
        zoom.SelectedIndex=1;nav.SelectedIndex=0;scroll.ScrollToTop();pump();
    }
    private static List<Baseline> MeasurePreviousRelease(Action<bool,string> check) {
        string executable=Path.GetFullPath("artifacts/publish/UI02-win-x64/ScheduleDesk.Desktop.exe");
        string originalHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.ChangeExtension(executable,"dll"))));
        check(originalHash=="B2B1D025D1819DFF6673D402258E4254180D95DD26F21C17E5429601D520ACCA","R1 measured baseline is the verified original UI02 assembly");
        using var process=Process.Start(new ProcessStartInfo(executable){UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden})??throw new Exception("Original release start failed");
        process.WaitForInputIdle(10000);
        IntPtr hwnd=IntPtr.Zero;
        for(int i=0;i<100 && hwnd==IntPtr.Zero;i++){Thread.Sleep(100);process.Refresh();hwnd=process.MainWindowHandle;}
        check(hwnd!=IntPtr.Zero,"R1 original UI02 release available for read-only geometry audit");
        var results=new List<Baseline>();
        try {
            foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)}) {
                SetWindowPos(hwnd,IntPtr.Zero,0,0,size.Item1,size.Item2,0x16);Thread.Sleep(200);
                var root=AutomationElement.FromHandle(hwnd);
                var progress=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"放大总进度S曲线"));
                var risk=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"放大风险等级分布"));
                double dpi=GetDpiForWindow(hwnd),scale=dpi/96;
                check(progress!=null && risk!=null,"R1 original chart buttons identified by native UIA");
                // Original ExpandButton template has a 1 DIP border on each side.
                results.Add(new(size.Item1,size.Item2,dpi,Math.Max(1,progress!.Current.BoundingRectangle.Height/scale-2-39),Math.Max(0,risk!.Current.BoundingRectangle.Height/scale-2-43)));
            }
        } finally {process.CloseMainWindow();process.WaitForExit(10000);}
        return results;
    }
    private static void Compare(string leftPath,string rightPath,string output,string leftTitle,string rightTitle,string[] leftNotes,string[] rightNotes) {
        BitmapSource Load(string path){var decoder=BitmapDecoder.Create(new Uri(path),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);return decoder.Frames[0];}
        const int width=2400,height=1030;var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()) {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(238,242,244)),null,new(0,0,width,height));
            void Text(string value,double x,double y,double size,Brush brush)=>dc.DrawText(new FormattedText(value,System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),size,brush,1),new(x,y));
            Text("UI-02-R1 · 对照图（带标注的验收辅助图，非应用页面）",40,20,24,Brushes.DarkSlateGray);
            Text(leftTitle,40,65,19,Brushes.DarkSlateGray);Text(rightTitle,1240,65,19,Brushes.DarkSlateGray);
            dc.DrawImage(Load(leftPath),new(40,105,1120,630));dc.DrawImage(Load(rightPath),new(1240,105,1120,630));
            for(int i=0;i<4;i++){Text(leftNotes[i],40,765+i*45,18,Brushes.DarkSlateGray);Text(rightNotes[i],1240,765+i*45,18,Brushes.DarkSlateGray);}
            // Guides point to Hero, KPI and the main analysis region; do not alter source screenshots.
            void Guide(double origin,Rect source,string label,Brush color) {
                var rect=new Rect(origin+source.X*.7,105+source.Y*.7,source.Width*.7,Math.Min(source.Height,900-source.Y)*.7);
                dc.DrawRectangle(null,new Pen(color,2),rect);
                Text(label,rect.Left-24,rect.Top+4,16,color);
            }
            bool frozen=leftTitle.StartsWith("UX-");
            Guide(40,frozen?new(233,207,1340,170):new(346,275,1190,113),"①",Brushes.Teal);
            Guide(40,frozen?new(233,389,1340,92):new(346,400,1190,119),"②",Brushes.DarkOrange);
            Guide(40,frozen?new(233,493,1340,308):new(346,533,1190,306),"③",Brushes.SteelBlue);
            Guide(1240,new(346,275,1190,158),"①",Brushes.Teal);Guide(1240,new(346,445,1190,120),"②",Brushes.DarkOrange);Guide(1240,new(346,578,1190,525),"③",Brushes.SteelBlue);
        }
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(output);encoder.Save(stream);
    }
}

