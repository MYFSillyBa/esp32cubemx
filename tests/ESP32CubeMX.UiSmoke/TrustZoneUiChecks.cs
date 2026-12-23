using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckTrustZoneWindows(Stm32OfficialDatabase db,string output)
    {
        foreach(var (family,mode) in new[]{("STM32L552",Stm32TrustZoneProjectMode.WithTrustZone),("STM32U535",Stm32TrustZoneProjectMode.WithoutTrustZone)})
        {
            var entry=db.Entries.First(e=>e.ReferenceName.StartsWith(family,StringComparison.Ordinal)&&Stm32OfficialTrustZone.RequiresChoice(db.LoadDevice(e)));
            var p=Stm32OfficialProjectStore.Create(entry);p.Name="SecurityChoiceUi_"+entry.ReferenceName;
            var path=Path.Combine(output,entry.ReferenceName+"-security.stmx");
            Stm32OfficialProjectStore.Save(p,path);
            var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
            var w=(Window)Activator.CreateInstance(wt,db,path)!;currentWindow=w;w.Width=1400;w.Height=800;w.Show();
            Wait(()=>Find(w,"Stm32TrustZoneChoice")!=null,entry.ReferenceName+" displays the choice inline, before starting CubeMX");
            Check(w.OwnedWindows.Count==0 && Stm32OfficialProjectStore.Load(path).TrustZoneMode==null,entry.ReferenceName+": neither a default TrustZone mode nor an extra dialog is forced");
            ClickButton(w,"校验");
            Check(Find(w,"Stm32TrustZoneChoice")!=null&&w.OwnedWindows.Count==0,entry.ReferenceName+": requesting validation without a choice stays in the same workspace");
            Shot(w,Path.Combine(output,entry.ReferenceName+"-security-choice.png"));
            var b=Find(w,mode==Stm32TrustZoneProjectMode.WithTrustZone?"Stm32TrustZoneWith":"Stm32TrustZoneWithout")??throw new InvalidOperationException("no explicit choice buttons");
            Click(w,b);
            Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true}&&Fields(w).OfType<TextBlock>().Any(t=>t.Text?.Contains("校验通过")==true),entry.ReferenceName+" validates the explicitly chosen security context",TimeSpan.FromSeconds(120));
            ClickButton(w,"保存");var saved=Stm32OfficialProjectStore.Load(path);
            Check(saved.TrustZoneMode==mode && Stm32OfficialTrustZone.ReadChoice(saved.VerifiedIoc)==mode,entry.ReferenceName+": the official IOC and the saved project carry exactly "+mode);
            w.Close();Pump();
            var reopened=(Window)Activator.CreateInstance(wt,db,path)!;currentWindow=reopened;reopened.Width=1400;reopened.Height=800;reopened.Show();
            Wait(()=>Button(reopened,"时钟配置") is {IsEffectivelyEnabled:true}&&Fields(reopened).OfType<TextBlock>().Any(t=>t.Text?.Contains("校验通过")==true),entry.ReferenceName+" reopens its explicit project context without prompting again",TimeSpan.FromSeconds(120));
            Check(Find(reopened,"Stm32TrustZoneChoice")==null&&reopened.OwnedWindows.Count==0,entry.ReferenceName+": a confirmed saved mode is reused without another choice");
            ClickButton(reopened,"保存");reopened.Close();Pump();
        }
    }
    private static void CheckNonBinaryContext(Stm32OfficialDatabase db,string output)
    {
        var entry=db.Entries.First(e=>e.ReferenceName=="STM32N657Z0HxQ");var device=db.LoadDevice(entry);
        var p=Stm32OfficialProjectStore.Create(entry);p.Name="ContextUi_N6";
        Check(Stm32OfficialTrustZone.AvailableContexts(device).Contains("FullSecure")&&!Stm32OfficialTrustZone.RequiresChoice(device),"N6 exposes two different secure configurations, not an enable/disable switch");
        var path=Path.Combine(output,entry.ReferenceName+"-context.stmx");Stm32OfficialProjectStore.Save(p,path);
        var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(wt,db,path)!;currentWindow=w;w.Width=1400;w.Height=800;w.Show();
        Wait(()=>Find(w,"Stm32ProjectContextChoice")!=null,"N6 inline context selection");
        Check(Find(w,"Stm32TrustZoneWithout")==null&&Find(w,"Stm32ProjectContext-SecureNSecure")!=null,"N6 presents actual ST contexts without a fake 'disable TrustZone' option");
        Shot(w,Path.Combine(output,entry.ReferenceName+"-context-choice.png"));
        Click(w,Find(w,"Stm32ProjectContext-FullSecure")!);
        Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true}&&Fields(w).OfType<TextBlock>().Any(t=>t.Text?.Contains("校验通过")==true),"N6 chosen project context official validation",TimeSpan.FromSeconds(120));
        ClickButton(w,"保存");var result=Stm32OfficialProjectStore.Load(path);
        Check(result.ContextProjectName=="FullSecure"&&Stm32OfficialTrustZone.ReadContext(result.VerifiedIoc)=="FullSecure","N6 official and saved project both retained explicit FullSecure");
        w.Close();Pump();currentWindow=null;
    }

}
