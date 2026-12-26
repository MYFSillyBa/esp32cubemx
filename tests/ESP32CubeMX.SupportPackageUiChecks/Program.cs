using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;
using ESP32CubeMX.Desktop;

internal static class Program
{
    private static int checks;
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("Usage: dotnet run --project tests/ESP32CubeMX.SupportPackageUiChecks -- <output dir> [valid local support archive]");
            return 2;
        }
        string output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        string sandbox = Path.Combine(output,"isolated-" + Guid.NewGuid().ToString("N"));
        var mgr = new Stm32SupportPackageManager(sandbox);
        var imported = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var type=typeof(App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32SupportPackageWindow",throwOnError:true)!;
        Func<Task<string?>> choose=()=>Task.FromResult<string?>(imported);
        var window=(Window)Activator.CreateInstance(type,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance,null,[mgr,choose],null)!;
        try
        {
            window.Show(); Pump();
            Check(window.Title!.Contains("STM32 支持包管理"),"single STM32 pack manager window opened");
            var top=Find<TextBlock>(window,"SupportPackPageTitle"); var importControl=Find<Button>(window,"SupportPackImportFile");
            Check(top.TranslatePoint(new Point(0,0),window)!.Value.Y < importControl.TranslatePoint(new Point(0,0),window)!.Value.Y && importControl.TranslatePoint(new Point(0,0),window)!.Value.Y > window.Bounds.Height/2,"title and import controls are placed in separate visible rows");
            var tree=Find<TreeView>(window,"SupportPackTree");
            Check(Find<Button>(window,"SupportPackInstall").IsEnabled==false&&Find<Button>(window,"SupportPackUninstall").IsEnabled==false,"no version selected, mutation buttons disabled");
            var initial=mgr.Snapshot();
            Check(initial.Count>0&&tree.Items.Count>0,"installed or listed packs appear as actual tree nodes");
            Capture(window,"support-pack-manager");
            var search=Find<TextBox>(window,"SupportPackSearch");
            search.Text="this-does-not-exist-867ac11";Pump();
            Check(tree.Items.Count==0&&Find<TextBlock>(window,"SupportPackSummary").Text!.Contains("无匹配"),"search shows empty result");
            search.Text="";Pump();
            Check(tree.Items.Count>0,"clearing search restores packs");
            var filter=Find<ComboBox>(window,"SupportPackFilter");
            filter.SelectedIndex=1;Pump();
            Check(tree.Items.OfType<TreeViewItem>().SelectMany(f=>f.Items.OfType<TreeViewItem>()).SelectMany(p=>p.Items.OfType<TreeViewItem>()).All(x=>x.Tag is Stm32SupportPackageVersion v&&(v.Installed||v.Bundled)),"installed filter excludes available-only rows");
            filter.SelectedIndex=0;Pump();
            Click(window,Find<Button>(window,"SupportPackRefresh"));
            Wait(()=>Find<Button>(window,"SupportPackRefresh").IsEnabled,"finish supported index refresh");
            Check(Find<TextBlock>(window,"SupportPackStatus").Text!.Contains("目录已刷新"),"refresh really ran through manager and returned inventory");
            Check(tree.Items.OfType<TreeViewItem>().SelectMany(f=>f.Items.OfType<TreeViewItem>()).SelectMany(p=>p.Items.OfType<TreeViewItem>()).Any(x=>x.Header?.ToString() is {} h&&(h.Contains("在线可下载")||h.Contains("链接不可用")||h.Contains("离线索引"))),"actual link-probe status visible (offline results are explicitly undetermined)");

            Click(window,Find<Button>(window,"SupportPackCollapse"));
            Check(tree.Items.OfType<TreeViewItem>().All(x=>!x.IsExpanded),"collapse series");
            Click(window,Find<Button>(window,"SupportPackExpand"));
            Check(tree.Items.OfType<TreeViewItem>().All(x=>x.IsExpanded),"expand series");
            var readOnly=initial.FirstOrDefault(x=>x.Bundled);
            if(readOnly is not null)
            {
                ChooseRow(window,tree,readOnly.Id,readOnly.Version);
                Check(Find<TextBlock>(window,"SupportPackDetails").Text!.Contains(readOnly.Version),"real version detail");
                Check(!Find<Button>(window,"SupportPackUninstall").IsEnabled,"external or bundled pack cannot be uninstalled");
            }
            var url=Find<TextBox>(window,"SupportPackUrl");
            url.Text="not-a-valid-URL";Pump();Click(window,Find<Button>(window,"SupportPackImportUrl"));
            Check(Find<TextBlock>(window,"SupportPackStatus").Text!.Contains("HTTPS"),"invalid URL is rejected locally, no network call");
            if(imported is not null)
            {
                // This is a real manager archive import via the same production
                // button, with only the OS file-picker response injected.
                Click(window,Find<Button>(window,"SupportPackImportFile"));
                Wait(()=>Find<Button>(window,"SupportPackImportFile").IsEnabled,"finish archive import");
                Check(Find<TextBlock>(window,"SupportPackStatus").Text!.Contains("已导入"),"package import confirmed by core manager");
                var after=mgr.Snapshot();
                var newRow=after.Single(x=>x.Installed&&!x.Bundled&&!initial.Any(a=>a.Id==x.Id&&a.Version==x.Version&&a.Installed&&!a.Bundled));
                Check(newRow.Installed,"new managed version exists");
                ChooseRow(window,tree,newRow.Id,newRow.Version);
                Check(Find<Button>(window,"SupportPackUninstall").IsEnabled,"managed version permits uninstall");
                Capture(window,"support-pack-installed");
                Click(window,Find<Button>(window,"SupportPackUninstall"));
                Wait(()=>window.OwnedWindows.OfType<Window>().Any(x=>x.Title=="卸载支持包"),"uninstall confirmation");
                var confirm=window.OwnedWindows.OfType<Window>().Single(x=>x.Title=="卸载支持包");
                Click(confirm,Find<Button>(confirm,"SupportPackRemoveCancel"));
                Wait(()=>Find<Button>(window,"SupportPackUninstall").IsEnabled,"return after cancel");
                Check(mgr.Snapshot().Any(x=>x.Id==newRow.Id&&x.Version==newRow.Version&&x.Installed&&!x.Bundled),"cancel preserves package");
                Click(window,Find<Button>(window,"SupportPackUninstall"));
                Wait(()=>window.OwnedWindows.OfType<Window>().Any(x=>x.Title=="卸载支持包"),"uninstall second confirmation");
                confirm=window.OwnedWindows.OfType<Window>().Single(x=>x.Title=="卸载支持包");
                Click(confirm,Find<Button>(confirm,"SupportPackRemoveConfirm"));
                Wait(()=>Find<Button>(window,"SupportPackImportFile").IsEnabled,"finish removal");
                Check(!mgr.Snapshot().Any(x=>x.Id==newRow.Id&&x.Version==newRow.Version&&x.Installed&&!x.Bundled),"confirmed uninstall removes only selected version");
                Check(initial.Where(x=>x.Bundled||x.Installed).All(x=>mgr.Snapshot().Any(y=>y.Id==x.Id&&y.Version==x.Version&&y.Installed==x.Installed&&y.Bundled==x.Bundled)),"initial packages retained");
                Capture(window,"support-pack-uninstalled");
            }
            else Console.WriteLine("Archive action checks skipped: supply an isolated valid support archive as argument.");
            Console.WriteLine($"Support package UI checks: {checks} passed; outputs {output}");return 0;
        }
        finally { if(window.IsVisible)window.Close(); Pump(); }
        void Capture(Window w,string name){Pump();using var image=w.CaptureRenderedFrame()??throw new InvalidOperationException("window capture unavailable");image.Save(Path.Combine(output,name+".png"));}
    }
    private static void ChooseRow(Window w,TreeView tree,string id,string version)
    {
        var row=tree.Items.OfType<TreeViewItem>().SelectMany(f=>f.Items.OfType<TreeViewItem>())
            .SelectMany(p=>p.Items.OfType<TreeViewItem>()).First(item=>item.Tag is Stm32SupportPackageVersion r&&r.Id==id&&r.Version==version);
        Click(w,row);Pump();
        Check(Find<TextBlock>(w,"SupportPackHeading").Text!.Contains(id),"select version "+id+" "+version);
    }
    private static void Check(bool ok,string desc){if(!ok)throw new InvalidDataException(desc);checks++;Console.WriteLine("PASS "+desc);}
    private static T Find<T>(Window w,string id) where T:Control=>w.GetVisualDescendants().OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Pump(){Dispatcher.UIThread.RunJobs();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();}
    private static void Wait(Func<bool> ready,string label)
    {
        var t=Stopwatch.StartNew();while(!ready()){if(t.Elapsed>TimeSpan.FromSeconds(60))throw new TimeoutException(label);Pump();Thread.Sleep(10);}Pump();
    }
    private static void Click(Window w,Control c)
    {
        c.BringIntoView();Pump();var p=c.TranslatePoint(new Point(c.Bounds.Width/2,c.Bounds.Height/2),w)??throw new InvalidOperationException("control is not displayed");
        w.MouseMove(p);w.MouseDown(p,MouseButton.Left);w.MouseUp(p,MouseButton.Left);Pump();
    }
}
