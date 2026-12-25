using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeAdcUi(Stm32OfficialDatabase db,string output)
    {
        var e=db.Entries.First(x=>x.ReferenceName=="STM32F407VGTx");var initial=new Stm32NativeEngine(db).Confirm(Stm32OfficialProjectStore.Create(e));
        if(!initial.Succeeded)throw new InvalidDataException(string.Join(";",initial.Errors));string file=Path.Combine(output,"adc-native-ui.stmx");
        Stm32OfficialProjectStore.Save(initial.Project!,file);
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(type,db,file)!;w.Width=1100;w.Height=780;w.Show();currentWindow=w;
        Control Get(string id)=>Find(w,id)??throw new InvalidDataException("Missing "+id);
        Stm32OfficialProject Model()=>(Stm32OfficialProject)type.GetField("project",f)!.GetValue(w)!;
        IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(Model().VerifiedIoc);
        bool Valid()=>type.GetProperty("IsVerified",f)?.GetValue(w)is true&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
        void Tab(string title){Click(w,((TabControl)Get("Stm32ConfigurationTabs")).Items.OfType<TabItem>().Single(t=>Equals(t.Header,title)));}
        try{
            Wait(Valid,"fresh ADC native project");
            ((TextBox)Get("Stm32ResourceSearch")).Text="ADC1";Pump();Click(w,Get("Stm32Resource-ADC1"));
            var picker=(ComboBox)Get("Stm32PeripheralMode");picker.SelectedItem="IN0";Pump();
            Wait(()=>Valid()&&Ioc().GetValueOrDefault("SH.ADCx_IN0.0")=="ADC1_IN0,IN0","ADC1 mode actual shared rank committed");
            var adcPin=Stm32IocDocument.ActivePins(Model().VerifiedIoc).Single(x=>x.Value=="ADCx_IN0").Key;
            Check(ToolTip.GetTip(Get("stm32-pin-"+adcPin))?.ToString()?.Contains("ADC1_IN0")==true&&Fields(w).OfType<TextBlock>().Any(t=>t.Text=="输入通道 0 · IN0 · 1 个引脚"),"ADC diagram label and mode count use actual shared ADC1 owner");
            var sampling=(ComboBox)Get("Stm32Field-ADC1-SamplingTime");Check(Get("Stm32Field-ADC1-Channel") is TextBlock&&Get("Stm32Field-ADC1-Rank") is TextBlock,"single channel/rank readonly, sampling enum directly available");
            sampling.SelectedItem=sampling.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value=="ADC_SAMPLETIME_480CYCLES");Pump();
            Check(Ioc()["ADC1.SamplingTime-0#ChannelRegularConversion"]=="ADC_SAMPLETIME_480CYCLES","sampling editor applied exact ranked IOC key");
            Shot(w,Path.Combine(output,"F407-ADC1-native.png"));
            Tab("DMA");var req=(ComboBox)Get("Stm32DmaRequest-ADC1");req.SelectedItem="ADC1";Pump();Click(w,Get("Stm32DmaAdd"));
            Wait(()=>Ioc().GetValueOrDefault("Dma.ADC1.0.Instance")=="DMA2_Stream0"&&Valid(),"ADC1 DMA actual route and IRQ");
            Check(Ioc()["Dma.ADC1.0.MemDataAlignment"]=="DMA_MDATAALIGN_HALFWORD"&&Get("Stm32DmaField-ADC1-Mode") is TextBlock,"ADC halfword alignment, unsupported cyclic linkage shown readonly");
            Click(w,Get("Stm32DmaRemove"));Pump();Wait(()=>!Ioc().ContainsKey("Dma.ADC1.0.Instance"),"remove ADC DMA");
            picker=(ComboBox)Get("Stm32PeripheralMode");picker.SelectedItem="IN1";Pump();
            Wait(()=>Ioc().GetValueOrDefault("ADC1.Channel-0#ChannelRegularConversion")=="ADC_CHANNEL_1"&&Valid(),"channel reconfigured with no stale ADC route");
            Check(Ioc()["ADC1.SamplingTime-0#ChannelRegularConversion"]=="ADC_SAMPLETIME_480CYCLES","sampling kept on channel change");
            ClickButton(w,"保存");Pump();Check(Stm32IocDocument.Parse(Stm32OfficialProjectStore.Load(file).VerifiedIoc)["ADC1.Channel-0#ChannelRegularConversion"]=="ADC_CHANNEL_1","save/reopen retains native ADC single channel");
        }finally{type.GetField("dirty",f)?.SetValue(w,false);w.Close();Pump();}
    }
}
