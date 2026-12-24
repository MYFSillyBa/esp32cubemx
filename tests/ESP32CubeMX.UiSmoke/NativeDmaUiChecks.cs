using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeDmaUi(Stm32OfficialDatabase db,string output)
    {
        var entry=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");var p=Stm32OfficialProjectStore.Create(entry);
        var initial=new Stm32NativeEngine(db).Confirm(p);if(!initial.Succeeded)throw new InvalidDataException(string.Join(";",initial.Errors));
        var file=Path.Combine(output,"native-dma-ui.stmx");Stm32OfficialProjectStore.Save(initial.Project!,file);
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(type,db,file)!;w.Width=1100;w.Height=780;w.Show();currentWindow=w;
        Control Get(string id)=>Find(w,id)??throw new InvalidDataException("Missing "+id);
        Stm32OfficialProject Model()=>(Stm32OfficialProject)type.GetField("project",f)!.GetValue(w)!;
        IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(Model().VerifiedIoc);
        bool Valid()=>type.GetProperty("IsVerified",f)?.GetValue(w) is true&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
        void Tab(string header){var tab=((TabControl)Get("Stm32ConfigurationTabs")).Items.OfType<TabItem>().Single(t=>Equals(t.Header,header));Click(w,tab);}
        void Req(string id){var box=(ComboBox)Get("Stm32DmaRequest-USART1");box.SelectedItem=box.Items.OfType<string>().Single(v=>v==id);Pump();}
        try{
            Wait(Valid,"fresh native workspace");
            var search=(TextBox)Get("Stm32ResourceSearch");search.Text="USART1";Pump();Click(w,Get("Stm32Resource-USART1"));Tab("DMA");Req("USART1_RX");
            Check(!(Get("Stm32DmaAdd") as Button)!.IsEnabled,"unconfigured USART cannot create speculative DMA requests");
            var mode=(ComboBox)Get("Stm32PeripheralMode");mode.SelectedItem="Asynchronous";Pump();
            Wait(()=>Valid()&&Ioc().Values.Contains("USART1_RX"),"USART actual pins assigned");
            // Rebuilt tab and request choice survive the transaction.
            Check((Get("Stm32DmaRequest-USART1") as ComboBox)?.SelectedItem as string=="USART1_RX","active DMA request choice retained");
            Check(Get("Stm32DmaAdd").IsEffectivelyEnabled,"native schema confirms add button available");
            var existingViewport=Get("stm32-pin-viewport");var existingResource=Get("Stm32Resource-USART1");var pinBefore=Fields(w).OfType<Button>().First(b=>Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("stm32-pin-")==true);
            var sw=Stopwatch.StartNew();Click(w,Get("Stm32DmaAdd"));Wait(()=>Valid()&&Ioc().GetValueOrDefault("Dma.USART1_RX.0.Instance")=="DMA1_Stream0","add committed via UI");
            var addMs=sw.Elapsed.TotalMilliseconds;
            Check(ReferenceEquals(existingViewport,Get("stm32-pin-viewport"))&&ReferenceEquals(existingResource,Get("Stm32Resource-USART1"))&&Fields(w).OfType<Button>().Any(b=>ReferenceEquals(b,pinBefore)),"DMA add with unchanged pinout keeps resource and physical drawing controls");
            Check(Get("Stm32DmaField-USART1_RX-Mode") is ComboBox&&Get("Stm32DmaField-USART1_RX-Direction") is TextBlock,"actual editable enum and derived readonly settings distinguished");
            Shot(w,Path.Combine(output,"H723-native-DMA.png"));
            var routes=(ComboBox)Get("Stm32DmaLane-USART1_RX");Check(routes.Items.OfType<string>().Contains("DMA2_Stream5")&&routes.IsEnabled,"lane picker comes from checked device route mapping");
            sw.Restart();routes.SelectedItem="DMA2_Stream5";Pump();Wait(()=>Ioc().GetValueOrDefault("Dma.USART1_RX.0.Instance")=="DMA2_Stream5"&&Valid(),"native flow change");var moveMs=sw.Elapsed.TotalMilliseconds;
            Check(Ioc().ContainsKey("NVIC.DMA2_Stream5_IRQn")&&!Ioc().ContainsKey("NVIC.DMA1_Stream0_IRQn"),"selecting native lane updates correct IRQ");
            var priority=(ComboBox)Get("Stm32DmaField-USART1_RX-Priority");sw.Restart();priority.SelectedItem=priority.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value=="DMA_PRIORITY_HIGH");Pump();Wait(()=>Ioc().GetValueOrDefault("Dma.USART1_RX.0.Priority")=="DMA_PRIORITY_HIGH","typed priority selection");var editMs=sw.Elapsed.TotalMilliseconds;
            Check(ReferenceEquals(existingViewport,Get("stm32-pin-viewport"))&&ReferenceEquals(existingResource,Get("Stm32Resource-USART1")),"DMA flow and priority settings reuse the existing physical and navigation controls");
            long allocated=GC.GetTotalAllocatedBytes();sw.Restart();
            for(int i=0;i<12;i++){
                var edit=(ComboBox)Get("Stm32DmaField-USART1_RX-Priority");string token=i%2==0?"DMA_PRIORITY_LOW":"DMA_PRIORITY_HIGH";
                edit.SelectedItem=edit.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value==token);Pump();
                if(Ioc()["Dma.USART1_RX.0.Priority"]!=token)throw new InvalidDataException("Repeated edit failed "+i);
            }
            Check(ReferenceEquals(existingViewport,Get("stm32-pin-viewport"))&&Fields(w).OfType<Button>().Any(b=>ReferenceEquals(b,pinBefore)),"12 repeated native parameter edits retain a single drawing (no package control churn)");
            Console.WriteLine($"H723 12 sequential DMA edits {sw.Elapsed.TotalMilliseconds:F1}ms {(GC.GetTotalAllocatedBytes()-allocated)/1024.0:F0} KiB cumulative managed allocated bytes (not resident memory).");
            Req("USART1_TX");Click(w,Get("Stm32DmaAdd"));Wait(()=>Ioc().GetValueOrDefault("Dma.USART1_TX.1.Instance")=="DMA1_Stream0","TX route excludes assigned RX");
            Req("USART1_RX");Check(!((ComboBox)Get("Stm32DmaLane-USART1_RX")).Items.OfType<string>().Contains("DMA1_Stream0"),"occupied TX stream hidden from RX menu");
            Click(w,Get("Stm32DmaRemove"));Wait(()=>Ioc().GetValueOrDefault("Dma.USART1_TX.0.Instance")=="DMA1_Stream0"&&Ioc().GetValueOrDefault("Dma.RequestsNb")=="1","remove compacts index");
            ClickButton(w,"保存");Pump();var reopened=Stm32IocDocument.Parse(Stm32OfficialProjectStore.Load(file).VerifiedIoc);
            Check(reopened.GetValueOrDefault("Dma.USART1_TX.0.Instance")=="DMA1_Stream0"&&!reopened.ContainsKey("NVIC.DMA2_Stream5_IRQn"),"normal Save/reopen preserves only remaining TX/IRQ");
            Console.WriteLine($"H723_NATIVE_DMA_UI addToConfirmedMs={addMs:F1},flowToConfirmedMs={moveMs:F1},typedPriorityToConfirmedMs={editMs:F1}");
        }finally{type.GetField("dirty",f)?.SetValue(w,false);w.Close();Pump();}
    }
}
