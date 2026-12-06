using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScheduleDesk.Application;
using ScheduleDesk.Desktop;
using ScheduleDesk.Desktop.Forecast;
using ScheduleDesk.Domain;
internal static class Program {
    private static int checks;
    private static bool suppressAutomaticCaptures;
    private static readonly List<string> bindingErrors=[];
    [STAThread] public static int Main(string[] args) {
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        suppressAutomaticCaptures=args.Contains("--no-capture");
        string output=Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/verification/ui01");
        Directory.CreateDirectory(output);
        using var log=new StreamWriter(Path.Combine(output,"tests.log")) { AutoFlush=true };
        Console.SetOut(TextWriter.Synchronized(new TeeWriter(Console.Out,log)));
        try {
            Console.WriteLine($"UI-01 native WPF verification | {DateTimeOffset.Now:O}");
            Console.WriteLine($"OS={Environment.OSVersion}; Runtime={Environment.Version}; Process={Environment.Is64BitProcess}");
            if (args.Contains("--mspdi-review-gate-only")) return MspdiReviewGateChecks.Run();
            if (args.Contains("--dossier-export-negative-only")) return DossierExportNegativeChecks.Run();
            if(args.Contains("--window-startup")) {
                var startupApp=new App(); startupApp.InitializeComponent(); startupApp.ShutdownMode=ShutdownMode.OnExplicitShutdown;
                var startupWindow=new MainWindow();
                Check(startupWindow.WindowState==WindowState.Maximized,"Main window defaults to maximized before display");
                Check(startupWindow.ResizeMode==ResizeMode.CanResize,"Standard minimize, restore, and close controls remain enabled");
                startupWindow.Show(); Pump();
                Check(startupWindow.WindowState==WindowState.Maximized,"Main window opens maximized");
                startupWindow.WindowState=WindowState.Normal; Pump();
                Check(startupWindow.WindowState==WindowState.Normal,"Main window can be restored");
                startupWindow.WindowState=WindowState.Maximized; Pump();
                Check(startupWindow.WindowState==WindowState.Maximized,"Main window can be maximized again");
                startupWindow.Close(); Pump(); startupApp.Shutdown();
                Console.WriteLine($"PASS: {checks} checks. Window startup behavior only.");
                return 0;
            }
            var vm=new ShellViewModel(new MockProjectContextReader());
            Check(vm.Project.Reliability==Reliability.Mock,"Project reliability explicitly Mock");
            Check(vm.Workspaces.Count==5 && vm.Workspaces.Select(p=>p.Key).Distinct().Count()==5,"Five distinct workspaces");
            var project=vm.Project;
            foreach(var page in vm.Workspaces) { vm.NavigateCommand.Execute(page); Check(vm.Current==page && vm.Selection.ProjectId==project.Id && vm.Selection.NavigationSource==page.Key,"Navigation state "+page.Key); }
            int events=0; vm.PropertyChanged+=(_,_)=>events++;
            vm.UiScale=3; Check(vm.UiScale==1.25,"Zoom maximum"); vm.UiScale=.1; Check(vm.UiScale==.8 && events==2,"Zoom minimum and notification");
            try { vm.Navigate(new("bad","","","","","")); throw new Exception("Accepted unknown navigation"); } catch(ArgumentException) { Check(true,"Unknown workspace rejected"); }
            var task=new TaskId(Guid.Parse("ade161c0-3874-4cd3-812a-ccceac5e0183"));
            Check(task==new TaskId(task.Value),"Stable UUID value semantics");
            var app=new App(); app.InitializeComponent(); app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingListener(bindingErrors));
            PresentationTraceSources.DataBindingSource.Switch.Level=SourceLevels.Error;
            var window=new MainWindow { WindowStartupLocation=WindowStartupLocation.Manual,Left=0,Top=0 };
            window.Show(); Pump();
            if(args.Contains("--snapshot-browser-only")) {
                SnapshotBrowserChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in SQLite snapshot browser":"WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. SQLite read-only browser WPF integration.");return 0;
            }
            if(args.Contains("--p2d-workbench-only")) {
                P2DWorkbenchChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in P2-D F1 milestone workbench":"WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. P2-D F1 milestone workbench WPF integration.");return 0;
            }
            if(args.Contains("--mspdi-preflight-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                MspdiPreflightChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in MSPDI preflight":"WPF binding errors in MSPDI preflight: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. MSPDI read-only preflight integration.");return 0;
            }
            if(args.Contains("--ui05a-only") || args.Contains("--ui05b1-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                ForecastChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path),!args.Contains("--no-capture") && !args.Contains("--no-forecast-capture"));
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in UI-05A/UI-05B":"WPF binding errors in UI-05A/UI-05B: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. Forecast comparison targeted verification.");return 0;
            }
            if(args.Contains("--ui05b2-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                ForecastChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path),false);
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in UI-05B-2":"WPF binding errors in UI-05B-2: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-05B-2 targeted verification.");return 0;
            }
            if(args.Contains("--ui05c1-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                ForecastChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path),false);
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in UI-05C-1":"WPF binding errors in UI-05C-1: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-05C-1 targeted verification.");return 0;
            }
            if(args.Contains("--ui05c2-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                ForecastChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path),!args.Contains("--no-capture") && !args.Contains("--no-forecast-capture"));
                Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors in UI-05C-2":"WPF binding errors in UI-05C-2: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-05C-2 targeted verification.");return 0;
            }
            if(args.Contains("--ui05d-capture-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                var nav=(ListBox)window.FindName("WorkspaceNav");nav.SelectedIndex=3;Pump();
                var page=(ForecastView)window.FindName("ForecastPage");var forecastVm=window.ViewModel.Forecast;var tabs=page.AnalysisTabs;var picker=(ComboBox)page.FindName("ScenarioPicker");
                page.PageViewport.ScrollToEnd();
                for(var index=0;index<forecastVm.Candidates.Count;index++) {
                    picker.SelectedItem=forecastVm.Candidates[index];tabs.SelectedIndex=5;Pump();page.UpdateLayout();page.PageViewport.ScrollToEnd();Pump();
                    Capture(window,Path.Combine(output,$"ui05d-scenario-{(char)('A'+index)}-risk-decision.png"),true);
                }
                var tabNames=new[]{"node-detail","resource-load","cost-comparison","constraints","drivers","risk-decision"};
                for(var index=0;index<tabNames.Length;index++) { tabs.SelectedIndex=index;Pump();page.UpdateLayout();page.PageViewport.ScrollToEnd();Pump();Capture(window,Path.Combine(output,$"ui05d-tab-{tabNames[index]}.png"),true); }
                Check(bindingErrors.Count==0,"No WPF binding errors during UI-05D screenshot matrix: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-05D native WPF capture matrix.");return 0;
            }
            if(args.Contains("--ui05d-fixture-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                ForecastIntegrationChecks.Run(window,Check,Pump);
                Check(bindingErrors.Count==0,"No WPF binding errors during expanded UI-05D forecast fixtures: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-05D expanded forecast fixture and layout matrix.");return 0;
            }
            if(args.Contains("--cpm-bridge-only")) {
                window.WindowState=WindowState.Maximized;Pump();
                CpmBridgeChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,"No WPF binding errors during real CPM demo operation: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. Real CPM WPF bridge verification.");return 0;
            }
            if(args.Contains("--ux13-visual-only")) {
                Ux13VisualChecks.Run(window,Check,Pump);
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UX-1.3 approved visual/layout verification.");return 0;
            }
            if(args.Contains("--ux13-capture-only")) {
                window.WindowState=WindowState.Maximized;((ComboBox)window.FindName("ZoomPicker")).SelectedIndex=1;
                var nav=(ListBox)window.FindName("WorkspaceNav");var pageScroll=(ScrollViewer)window.FindName("PageScroll");
                nav.SelectedIndex=0;pageScroll.ScrollToTop();Pump();Capture(window,Path.Combine(output,"dashboard-ux13.png"));
                nav.SelectedIndex=1;
                var schedule=window.ViewModel.Schedule;var featuredTask=schedule.AllRows.Single(row=>row.WbsCode=="1.2.2.1");
                schedule.Inspector.IsExpanded=true;schedule.SelectTask(featuredTask.TaskId);Pump();window.UpdateLayout();
                Capture(window,Path.Combine(output,"schedule-ux13.png"));
                nav.SelectedIndex=2;Pump();((ScrollViewer)((FrameworkElement)window.FindName("RollingPlanPage")).FindName("RollingPageScroll")).ScrollToTop();Pump();Capture(window,Path.Combine(output,"lookahead-ux13.png"));
                Check(bindingErrors.Count==0,"No WPF binding errors during UX-1.3 screenshot capture");
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. Three native maximized WPF screenshots captured.");return 0;
            }
            if(args.Contains("--ui03d-perf-only")) {
                Ui03DPerformanceChecks.Run(window,output,Check,Pump);
                Check(bindingErrors.Count==0,"No WPF binding errors during UI-03D scale fixture: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-03D performance fixtures only.");return 0;
            }
            if(args.Contains("--ui03b3-only")) {
                GanttRelationshipChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-03B-3 targeted verification.");return 0;
            }
            if(args.Contains("--ui03c1-only")) {
                ActivityInspectorChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-inspector-capture")));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-03C-1 targeted verification.");return 0;
            }
            if(args.Contains("--ui03c2-only")) {
                ActivityInspectorNavigationChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-inspector-capture")));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-03C-2 targeted verification.");return 0;
            }
            if(args.Contains("--ui04a-only")) {
                RollingPlanChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-lookahead-capture")));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-04A targeted verification.");return 0;
            }
            if(args.Contains("--ui04b-only")) {
                RollingPlanLinkChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-04B targeted verification.");return 0;
            }
            if(args.Contains("--ui04c1-only")) {
                RollingConstraintChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-04C-1 targeted verification.");return 0;
            }
            if(args.Contains("--ui04c2-only")) {
                RollingProgressChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,true));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-04C-2 targeted verification.");return 0;
            }
            if(args.Contains("--ui04d-fixture-only")) {
                RollingPlanIntegrationChecks.Run(window,Check,Pump);
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-04D independent fixtures only.");return 0;
            }
            if(args.Contains("--ui03b2-only")) {
                GanttSyncChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path));
                Check(bindingErrors.Count==0,"No WPF binding errors: "+string.Join(" | ",bindingErrors));
                window.Close();app.Shutdown();Console.WriteLine($"PASS: {checks} checks. UI-03B-2 targeted verification.");return 0;
            }
            window.WindowState=WindowState.Normal; Pump();
            Console.WriteLine($"Actual monitor DPI: {VisualTreeHelper.GetDpi(window).PixelsPerInchX}; HWND={new System.Windows.Interop.WindowInteropHelper(window).Handle}");
            foreach(var size in new[]{(1600,900),(1280,720),(1920,1080)}) {
                var dpi=VisualTreeHelper.GetDpi(window);
                window.Width=size.Item1/dpi.DpiScaleX; window.Height=size.Item2/dpi.DpiScaleY;
                foreach(var scale in new[]{1.0,.8,1.25}) {
                    ((ComboBox)window.FindName("ZoomPicker")).SelectedIndex=scale==.8?0:scale==1?1:2; Pump();
                    foreach(var index in Enumerable.Range(0,5)) {
                        var nav=(ListBox)window.FindName("WorkspaceNav");
                        var container=(ListBoxItem)nav.ItemContainerGenerator.ContainerFromIndex(index);
                        var peer=new ListBoxItemAutomationPeer(nav.Items[index],new ListBoxAutomationPeer(nav));
                        ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select(); Pump();
                        container.BringIntoView(); Pump();
                        Check(container.IsVisible && container.IsSelected,"Selected navigation entry reachable");
                        Check(window.ViewModel.Current==window.ViewModel.Workspaces[index],"Native UIA navigation "+size+" / "+scale+" / "+index);
                        var title=(TextBlock)window.FindName("PageTitle");
                        Check(title.Text==window.ViewModel.Current.Title,"Binding updates page title");
                        foreach(var name in new[]{"ProjectHeader","ZoomPicker","ProjectContextBar","PageTitle"}) {
                            var element=(FrameworkElement)window.FindName(name);
                            Rect rect=element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                            Check(rect.Left>=-.5 && rect.Right<=window.ActualWidth+.5 && rect.Top>=-.5 && rect.Bottom<=window.ActualHeight+.5,"Visible bounds "+name);
                        }
                        var scroll=(ScrollViewer)window.FindName("PageScroll");
                        Check(scroll.ExtentWidth<=scroll.ViewportWidth+.5,"No horizontal overflow");
                        if(scale==1 || index==0) Capture(window,Path.Combine(output,$"wpf-{size.Item1}x{size.Item2}-zoom{scale*100:0}-page{index+1}.png"));
                    }
                }
            }
            // Exercise the actual zoom selector rather than only the view model.
            var zoom=(ComboBox)window.FindName("ZoomPicker");
            zoom.SelectedIndex=0; Pump(); Check(window.ViewModel.UiScale==.8,"Zoom picker 80%");
            zoom.SelectedIndex=2; Pump(); Check(window.ViewModel.UiScale==1.25,"Zoom picker 125%");
            zoom.SelectedIndex=1; Pump(); Check(window.ViewModel.UiScale==1,"Zoom picker 100%");
            if(args.Contains("--ui02")) DashboardChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path));
            if(args.Contains("--ui02-r1")) R1VisualChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path),!suppressAutomaticCaptures);
            if(args.Contains("--ui03a")) ScheduleChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-schedule-capture")));
            if(args.Contains("--ui03b1-r1")) GanttZoomChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-zoom-capture")));
            if(args.Contains("--ui03b2")) GanttSyncChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-sync-capture")));
            if(args.Contains("--ui03b3")) GanttRelationshipChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-relation-capture")));
            if(args.Contains("--ui03c1")) ActivityInspectorChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-inspector-capture")));
            if(args.Contains("--ui03c2")) ActivityInspectorNavigationChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-inspector-capture")));
            if(args.Contains("--ui04a")) RollingPlanChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-lookahead-capture")));
            if(args.Contains("--ui04b")) RollingPlanLinkChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-ui04b-capture")));
            if(args.Contains("--ui04c1")) RollingConstraintChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-ui04c1-capture")));
            if(args.Contains("--ui04c2")) RollingProgressChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-ui04c2-capture")));
            if(args.Contains("--ui04d")) RollingPlanIntegrationChecks.Run(window,Check,Pump);
            if(args.Contains("--ui05a")) ForecastChecks.Run(window,output,Check,Pump,(target,path)=>Capture(target,path,!args.Contains("--no-forecast-capture")));
            if(args.Contains("--ui05d")) ForecastIntegrationChecks.Run(window,Check,Pump);
            if(args.Contains("--ux13-visual")) Ux13VisualChecks.Run(window,Check,Pump);
            Check(bindingErrors.Count==0,bindingErrors.Count==0?"No WPF binding errors":"WPF binding errors: "+string.Join(" | ",bindingErrors));
            window.Width=1600; window.Height=900; ((ListBox)window.FindName("WorkspaceNav")).SelectedIndex=0; Pump();
            window.Close(); Pump();
            var reopened=new MainWindow(); reopened.Show(); Pump();
            Check(reopened.ViewModel.Project==project && reopened.ViewModel.Current.Key=="dashboard","Close and reopen isolated Mock context");
            reopened.Close(); app.Shutdown();
            Console.WriteLine($"PASS: {checks} checks. No business computation or persistence tested.");
            return 0;
        } catch(Exception e) {Console.WriteLine("FAIL: "+e); return 1;}
    }
    private static void Check(bool condition,string message) { if(!condition)throw new Exception(message); Console.WriteLine("PASS "+(++checks)+" "+message); }
    private static void Pump() { var frame=new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false)); Dispatcher.PushFrame(frame); }
    private static void Capture(Window window,string path,bool force=false) {
        if(suppressAutomaticCaptures && !force) return;
        window.UpdateLayout();
        // HWND PrintWindow captures the compositor surface. Wait for the live WPF
        // layout and the DWM frame to agree before recording screenshot evidence.
        Pump();System.Threading.Thread.Sleep(100);Pump();DwmFlush();
        var hwnd=new System.Windows.Interop.WindowInteropHelper(window).Handle;
        GetWindowRect(hwnd,out var rect);
        int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
        var source=GetWindowDC(hwnd);var dc=CreateCompatibleDC(source);var bitmap=CreateCompatibleBitmap(source,width,height);
        var previous=SelectObject(dc,bitmap);
        try {
            Check(PrintWindow(hwnd,dc,2),"Native HWND screenshot captured");
            BitmapSource image=System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            if(!HasRichContent(image)) {
                var dpi=VisualTreeHelper.GetDpi(window);
                int rw=Math.Max(1,(int)Math.Round(window.ActualWidth*dpi.DpiScaleX));
                int rh=Math.Max(1,(int)Math.Round(window.ActualHeight*dpi.DpiScaleY));
                var rtb=new RenderTargetBitmap(rw,rh,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                rtb.Render(window);
                image=rtb;
                width=rw;
                height=rh;
            }
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(path);encoder.Save(stream);
            Console.WriteLine($"SCREENSHOT {Path.GetFileName(path)} native pixels {width}x{height}");
        } finally {SelectObject(dc,previous);DeleteObject(bitmap);DeleteDC(dc);ReleaseDC(hwnd,source);}
    }
    private static bool HasRichContent(BitmapSource source) {
        int w=source.PixelWidth,h=source.PixelHeight;
        if(w<120 || h<120) return true;
        int stride=w*4;
        var buf=new byte[stride*h];
        var fmt=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        fmt.CopyPixels(buf,stride,0);
        var seen=new HashSet<uint>();
        for(int y=80;y<h-40;y+=40) {
            for(int x=40;x<w-40;x+=40) {
                int idx=y*stride+x*4;
                uint px=(uint)(buf[idx]|(buf[idx+1]<<8)|(buf[idx+2]<<16)|(buf[idx+3]<<24));
                seen.Add(px);
                if(seen.Count>6) return true;
            }
        }
        return false;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc,int width,int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    private sealed class BindingListener(List<string> errors):TraceListener {
        public override void Write(string? message){if(message!=null)errors.Add(message);}
        public override void WriteLine(string? message){if(message!=null)errors.Add(message);}
    }
    private sealed class TeeWriter(TextWriter first,TextWriter second):TextWriter {
        public override System.Text.Encoding Encoding=>System.Text.Encoding.UTF8;
        public override void Write(char value){first.Write(value);second.Write(value);}
        public override void WriteLine(string? value){first.WriteLine(value);second.WriteLine(value);}
    }
}

