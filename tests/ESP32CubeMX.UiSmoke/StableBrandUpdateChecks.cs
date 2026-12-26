using System.Reflection;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;
using ESP32CubeMX.Desktop;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckStableBrandAndUpdates(Stm32OfficialDatabase db,string output)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var assembly=typeof(MainWindow).Assembly;
        var version=assembly.GetName().Version!;
        Type View(string name)=>assembly.GetType("ESP32CubeMX.Desktop."+name,true)!;
        string[] Visible(Window w)=>w.GetVisualDescendants().OfType<Control>().Where(x=>x.IsEffectivelyVisible)
            .Select(c=>c is TextBlock t?t.Text:c is Button b?b.Content as string:c is CheckBox cb?cb.Content as string:null)
            .Where(x=>x is not null).Cast<string>().Append(w.Title??"").ToArray();
        bool Clean(Window w)=>!Visible(w).Any(t=>t.Contains("原生预览")||t.Contains("预览版")||t.Contains("仅手动更新")||t.Contains("Native Preview",StringComparison.OrdinalIgnoreCase));
        bool Shows(Window w,string s)=>Visible(w).Contains(s);
        void Capture(Window w,string name){Pump();using var image=w.CaptureRenderedFrame()??throw new InvalidDataException("no rendered frame");image.Save(Path.Combine(output,name+".png"));}
        void Stable(Window w,string context)=>Check(Clean(w),context+" has no preview-product branding");
        var main=new MainWindow{Width=1460,Height=900};
        var failures=new List<string>();
        void BaselineCheck(bool ok,string message){if(ok)Check(true,message);else{failures.Add(message);Console.WriteLine("FAIL: "+message);}}
        try
        {
            currentWindow=main;main.Show();Pump();
            var splash=(Window)Activator.CreateInstance(View("SplashWindow"),version)!;
            try{splash.Show();Pump();Check(Shows(splash,"SECubemx")&&Shows(splash,"v"+version.ToString(3)),"splash title and actual assembly version");Stable(splash,"splash");Capture(splash,"splash-stable");}
            finally{splash.Close();Pump();}
            BaselineCheck(Clean(main)&&Shows(main,"SECubemx")&&Shows(main,"欢迎使用 SECubemx"),"home header and welcome page display actual stable name");
            Capture(main,"welcome-stable");
            var home=Path.Combine(output,"isolated-updates");
            using var fake=new StableUpdateTransport(version);
            using var updater=new UpdateManager(version,dataDirectory:home,handler:fake);
            Window? settings=null;
            var constructor=View("SettingsDialog").GetConstructors(flags).Single();
            // Old stable builds did not have a test injection seam. Only use them
            // to demonstrate the original failure when no personal AI settings file exists.
            var aiSettings=new AiConnectionSettings();
            object?[] args=constructor.GetParameters().Length==7?
                [updater,version,main,(Func<IProgress<UpdateCheckProgress>,CancellationToken,Task<ReleaseUpdate?>>)((p,t)=>updater.CheckAsync(t,p)),CancellationToken.None,false,aiSettings]:
                [updater,version,main,(Func<IProgress<UpdateCheckProgress>,CancellationToken,Task<ReleaseUpdate?>>)((p,t)=>updater.CheckAsync(t,p)),CancellationToken.None,false];
            if(args.Length==6&&File.Exists(Path.Combine(ProductIdentity.DataHome,"ai-settings.json")))throw new InvalidOperationException("Legacy settings view cannot be mounted with personal AI settings present.");
            main.SettingsRequested+=w=>{
                settings=(Window)constructor.Invoke(args);settings.Show(w);return Task.CompletedTask;
            };
            ClickButton(main,"设置");
            Wait(()=>settings?.IsVisible==true,"settings opened through actual home button");
            var s=settings!;
            try
            {
                BaselineCheck(Clean(s)&&Button(s,"检查更新")?.IsEffectivelyEnabled==true,"settings shows enabled stable Check Update button");
                Check(Shows(s,"当前版本 "+version.ToString(3)),"settings displays installed assembly version");
                Capture(s,"settings-stable");
                Click(s,Find(s,"SupportPacksFromSettings")??throw new Exception("missing settings support packages entry"));
                Wait(()=>s.OwnedWindows.Any(x=>Find(x,"SupportPackTree")!=null),"settings package manager");
                var manager=s.OwnedWindows.OfType<Window>().Single();
                Check(Find(manager,"SupportPackClose")!=null,"settings opens the same in-app support package tree");
                Click(manager,Find(manager,"SupportPackClose")!);Pump();
                if(failures.Count>0)throw new InvalidOperationException(string.Join("; ",failures));

                // Real SettingsDialog -> same CheckAsync method as AppIntegration uses,
                // with a deterministic HTTP transport and private isolated test state.
                ClickButton(s,"检查更新");
                Wait(()=>fake.Requests==2,"manual check queried two release endpoints");
                Check(Button(s,"检查中…")?.IsEnabled==false&&Shows(s,"正在检查更新"),"manual check shows busy state and disables duplicate click");
                fake.Complete();
                Wait(()=>Shows(s,"当前已是最新版本")&&Button(s,"检查更新")?.IsEffectivelyEnabled==true,"latest check completed");
                Check(Shows(s,"100% · 2 / 2")&&fake.Requests==2,"latest state confirmed by both sources; button re-enabled");
                Stable(s,"latest status");Capture(s,"latest-stable");

                fake.Reset();fake.NewRelease=true;
                ClickButton(s,"检查更新");Wait(()=>fake.Requests==4,"second check queried both platforms");
                fake.Complete();
                Wait(()=>Button(s,"查看更新")?.IsEffectivelyVisible==true&&Button(s,"检查更新")?.IsEffectivelyEnabled==true,"new version available");
                Stable(s,"update available");Check(Shows(s,"发现新版本 "+fake.Tag),"new stable release tag displayed");
                ClickButton(s,"查看更新");
                Window? popup=null;
                Wait(()=>(popup=s.OwnedWindows.OfType<Window>().SingleOrDefault(w=>w.Title=="软件更新")) is not null,"real update dialog opens");
                Stable(popup!,"update dialog");Check(Shows(popup!,"SECubemx "+fake.Tag[1..])&&Button(popup!,"立即更新")?.IsEffectivelyEnabled==true&&Button(popup!,"下次启动安装")?.IsEffectivelyEnabled==true,"update dialog offers verified installer options");
                Capture(popup!,"update-stable");
                ClickButton(popup!,"取消");Wait(()=>popup!.IsVisible==false&&Button(s,"检查更新")?.IsEffectivelyEnabled==true,"cancel update without download");
                Check(fake.Requests==4&&updater.Scheduled is null,"view/cancel neither downloads nor schedules");
                fake.Reset();fake.Fail=true;
                ClickButton(s,"检查更新");Wait(()=>fake.Requests==6,"failed check queried both platforms");fake.Complete();
                Wait(()=>Shows(s,"检查更新失败")&&Button(s,"检查更新")?.IsEffectivelyEnabled==true,"failed check permits retry");
                Stable(s,"failed status");Check(!Shows(s,"当前已是最新版本"),"dual service failure not falsely certified latest");
            }
            finally{if(s.IsVisible)s.Close();Pump();}
            var file=Path.Combine(output,"stable-brand-esp32.espmx");
            ProjectStore.Save(new ProjectConfig{Name="Stable-brand-ESP32"},file);
            main.OpenProject(file);Pump();Check(main.HasProject&&main.Title=="SECubemx — Stable-brand-ESP32"&&Shows(main,"SECubemx"),"ESP32 project actual stable title/header");
            Stable(main,"ESP32 workspace");Capture(main,"esp32-stable");
            var entry=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");
            var confirmed=new Stm32NativeEngine(db).Confirm(Stm32OfficialProjectStore.Create(entry));
            if(!confirmed.Succeeded)throw new InvalidDataException(string.Join(";",confirmed.Errors));
            var stmx=Path.Combine(output,"stable-brand-stm32.stmx");Stm32OfficialProjectStore.Save(confirmed.Project!,stmx);
            var type=View("Stm32OfficialWindow");
            var stm=(Window)Activator.CreateInstance(type,db,stmx)!;
            try{
                currentWindow=stm;stm.Width=1460;stm.Height=900;stm.Show();
                Wait(()=>Find(stm,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true&&type.GetProperty("IsVerified",flags)?.GetValue(stm)is true,"STM32 workspace native load");
                Check(stm.Title!.StartsWith("SECubemx — ")&&Shows(stm,"SECubemx · STM32H723VGTx"),"STM32 project actual stable title/header");Stable(stm,"STM32 workspace");Capture(stm,"stm32-stable");
                ClickButton(stm,"时钟配置");Stable(stm,"STM32 clock view");Capture(stm,"stm32-clock-stable");
            }finally{type.GetField("dirty",flags)?.SetValue(stm,false);stm.Close();Pump();}
            Check(Equals(View("WindowsShellBrand").GetField("AppId",flags|BindingFlags.Static)?.GetRawConstantValue(),"MYFSillyBa.SECubemx")&&
                Equals(View("WindowsShellBrand").GetField("Name",flags|BindingFlags.Static)?.GetRawConstantValue(),"SECubemx"),"shell runtime identity and shortcut label unchanged");
            Check(assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product=="SECubemx"&&assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title=="SECubemx","assembly product and app metadata use stable product name");
        }
        finally{main.Close();Pump();}
    }

    private sealed class StableUpdateTransport(Version current):HttpMessageHandler
    {
        private TaskCompletionSource gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests;
        public bool NewRelease,Fail;
        public string Tag=>NewRelease?"v"+new Version(current.Major,current.Minor,current.Build+1):"v"+current.ToString(3);
        public void Reset()=>gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete()=>gate.TrySetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            bool github=uri.Host=="api.github.com"&&uri.AbsolutePath.EndsWith("/releases/latest",StringComparison.Ordinal);
            bool gitee=uri.Host=="gitee.com"&&uri.AbsolutePath.EndsWith("/raw/main/updates/latest.json",StringComparison.Ordinal);
            if(!github&&!gitee)throw new InvalidOperationException("No actual downloads or non-update network actions in this test.");
            Interlocked.Increment(ref Requests);await gate.Task.WaitAsync(token);
            if(Fail)return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{}")};
            string hash=new string('a',64);
            string json=github?JsonSerializer.Serialize(new{tag_name=Tag,body="Stable release notes",draft=false,prerelease=false,
                assets=new[]{new{name=UpdateManager.InstallerAsset,state="uploaded",size=2048,digest="sha256:"+hash}}}):
                JsonSerializer.Serialize(new{tag=Tag,size=2048,sha256=hash,notes="Stable release notes",force_update=false});
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
        }
    }
}