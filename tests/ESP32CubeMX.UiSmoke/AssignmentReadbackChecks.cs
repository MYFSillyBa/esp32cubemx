using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckAssignmentReadback(Stm32OfficialDatabase db,string output)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var native=new Stm32NativeEngine(db);
        foreach(var model in new[]{"STM32F103C8Tx","STM32F407VGTx"})
        {
            var entry=db.Entries.First(x=>x.ReferenceName==model);
            var d=db.LoadDevice(entry);
            var fresh=native.Confirm(Stm32OfficialProjectStore.Create(entry));
            if(!fresh.Succeeded)throw new InvalidDataException(string.Join(";",fresh.Errors));
            var mode=native.ChangePeripheralModeAsync(fresh.Project!,"ADC1","IN0").GetAwaiter().GetResult();
            if(!mode.Succeeded)throw new InvalidDataException(string.Join(";",mode.Errors));
            // Offline imported fixture: sparse slot deliberately differs from hardware Rank,
            // incomplete sampling and a same-numbered injected slot must not borrow values.
            var seed=Stm32OfficialProjectStore.Create(entry);
            var pin=Stm32IocDocument.ActivePins(mode.Project!.VerifiedIoc).Single(x=>x.Value=="ADCx_IN0").Key;
            seed.InitialIoc=mode.Project.VerifiedIoc.TrimEnd()+
                $"\n{pin}.GPIO_Label=BOARD_ANALOG\nADC1.Rank-5\\#ChannelRegularConversion=2\nADC1.Channel-5\\#ChannelRegularConversion=ADC_CHANNEL_1\n"+
                "ADC1.InjectedRank-5\\#ChannelInjectedConversion=1\nADC1.InjectedChannel-5\\#ChannelInjectedConversion=ADC_CHANNEL_2\n";
            var imported=native.Confirm(seed);if(!imported.Succeeded)throw new InvalidDataException(string.Join(";",imported.Errors));
            string file=Path.Combine(output,model+"-sequence.stmx");Stm32OfficialProjectStore.Save(imported.Project!,file);
            var w=(Window)Activator.CreateInstance(type,db,file)!;currentWindow=w;w.Width=1280;w.Height=800;
            try
            {
                w.Show();Pump();Wait(()=>Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true,"native import ready");
                Control Get(string id)=>Find(w,id)??throw new InvalidDataException("Missing "+id);
                void Select(string instance){((TextBox)Get("Stm32ResourceSearch")).Text=instance;Pump();Click(w,Get("Stm32Resource-"+instance));}
                string Raw()=>((Stm32OfficialProject)type.GetField("project",flags)!.GetValue(w)!).VerifiedIoc;
                var before=Raw();
                Select("ADC1");
                string[] Cell(string id)=>Get(id).GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text??"").ToArray();
                var regular=Cell("Stm32AdcRecord-ADC1-Regular-5");var injected=Cell("Stm32AdcRecord-ADC1-Injected-5");
                Check(regular.Any(t=>t.EndsWith("位次 2"))&&regular.Contains("通道：ADC_CHANNEL_1")&&regular.Contains("采样时间：未记录"),model+" recorded rank distinct from slot; missing sample not guessed");
                Check(injected.Any(t=>t.EndsWith("位次 1"))&&injected.Contains("通道：ADC_CHANNEL_2")&&Find(w,"Stm32Field-ADC1-SamplingTime")==null,model+" injected and regular slots separated without flat editor");
                Select(d.Peripherals.Single(x=>x.Name=="GPIO").Instance);
                string id="Stm32AssignedPin-"+pin+"-"+d.Pins.First(x=>x.Name==pin).Position;
                var search=(TextBox)Get("Stm32AssignedPinSearch");search.Text="no-match";Pump();
                Check(Find(w,id)==null,model+" no false positive for global filter");
                search.Text="BOARD_ANALOG";Pump();var row=(Button)Get(id);
                Check(row.Content?.ToString()?.Contains("ADC1_IN0")==true,model+" global GPIO includes shared analog pad and searches its user label");
                var chip=Get("stm32-pin-"+pin);var resource=Get("Stm32ResourceSearch");
                Click(w,row);
                Check(((TabControl)Get("Stm32PinInspector")).SelectedIndex==0&&((TextBox)Get("Stm32PinLabel")).Text=="BOARD_ANALOG",model+" row opens correct physical pin");
                Check(ReferenceEquals(chip,Get("stm32-pin-"+pin))&&ReferenceEquals(resource,Get("Stm32ResourceSearch"))&&Raw()==before,model+" navigation preserves package, search and entire IOC");
            }
            finally{type.GetField("dirty",flags)?.SetValue(w,false);w.Close();Pump();}
        }
    }
}