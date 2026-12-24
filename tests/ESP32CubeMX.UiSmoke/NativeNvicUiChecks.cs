using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeNvicUi(Stm32OfficialDatabase db,string output)
    {
        var e=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");var device=db.LoadDevice(e);var engine=new Stm32NativeEngine(db);
        var initial=engine.Confirm(Stm32OfficialProjectStore.Create(e));if(!initial.Succeeded)throw new InvalidDataException(string.Join(";",initial.Errors));
        string file=Path.Combine(output,"native-nvic.stmx");Stm32OfficialProjectStore.Save(initial.Project!,file);
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(type,db,file)!;w.Width=1100;w.Height=760;w.Show();currentWindow=w;
        Control Get(string id)=>Find(w,id)??throw new InvalidDataException("Missing "+id);
        Stm32OfficialProject Model()=>(Stm32OfficialProject)type.GetField("project",f)!.GetValue(w)!;
        IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(Model().VerifiedIoc);
        bool Valid()=>type.GetProperty("IsVerified",f)?.GetValue(w)is true&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
        void Select(string ip){((TextBox)Get("Stm32ResourceSearch")).Text=ip;Pump();Click(w,Get("Stm32Resource-"+ip));}
        void Priority(string name){var cb=(ComboBox)Get("Stm32NvicPriorityGroup");cb.SelectedItem=cb.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value==name);Pump();}
        void Search(string q){((TextBox)Get("Stm32NvicSearch")).Text=q;Pump();}
        try{
            Wait(Valid,"open native NVIC fixture");
            Select("RCC");var sysTabs=Fields(w).OfType<TabControl>().First(t=>t.Items.OfType<TabItem>().Any(t=>Equals(t.Header,"GPIO")));
            Check(sysTabs.Items.OfType<TabItem>().Count(x=>x.Content!=null)==1,"RCC initial system panel builds only selected tab");
            var all=Stm32NativeAuxiliary.DescribeNvic(db,device,Ioc());var sw=Stopwatch.StartNew();long allocated=GC.GetTotalAllocatedBytes();
            Select("NVIC");var boxes=Fields(w).OfType<CheckBox>().Count(c=>AutomationProperties.GetAutomationId(c)?.StartsWith("Stm32Irq-")==true);
            Check(all.Items.Count>64&&boxes==32,"global NVIC uses bounded page: "+boxes+"/"+all.Items.Count+" actual controls");
            Console.WriteLine($"H723 NVIC select+first-page: {sw.ElapsedMilliseconds}ms allocated delta {(GC.GetTotalAllocatedBytes()-allocated)/1024.0:F0} KiB total test/UI managed allocations");
            Check(((ComboBox)Get("Stm32NvicPriorityGroup")).Items.Count==5,"five documented group options from fresh H723");
            Priority("NVIC_PRIORITYGROUP_2");Wait(()=>Ioc().GetValueOrDefault("NVIC.PriorityGroup")=="NVIC_PRIORITYGROUP_2","native global group edit");
            Check(Ioc()["NVIC.SysTick_IRQn"]=="true:3:3:false:false:true:false:true:false","default SysTick kept lowest encoded priority after current group changes");
            Search("USART1_IRQn");Check(!(Get("Stm32Irq-USART1_IRQn") as CheckBox)!.IsEnabled,"not owned interrupt shown as unavailable");
            Select("USART1");var mode=(ComboBox)Get("Stm32PeripheralMode");mode.SelectedItem="Asynchronous";Pump();Wait(()=>Valid()&&Ioc().Values.Contains("USART1_RX"),"enable associated USART");
            var tabs=(TabControl)Get("Stm32ConfigurationTabs");Click(w,tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"NVIC")));
            Check(Get("Stm32Irq-USART1_IRQn").IsEffectivelyEnabled,"enabled USART permits its new IRQ record");
            Click(w,Get("Stm32Irq-USART1_IRQn"));Wait(()=>Ioc().GetValueOrDefault("NVIC.USART1_IRQn")?.StartsWith("true:0:0")==true,"toggle actual vector");
            ((ComboBox)Get("Stm32Irq-USART1_IRQn-NvicPriority")).SelectedItem="2";Pump();
            ((ComboBox)Get("Stm32Irq-USART1_IRQn-NvicSubpriority")).SelectedItem="1";Pump();
            Check(Ioc().GetValueOrDefault("NVIC.USART1_IRQn")=="true:2:1:false:false:true:true:true:true","priority editors use exact current bounds and retain vector flags");
            Select("NVIC");
            var choices=((ComboBox)Get("Stm32NvicPriorityGroup")).Items.OfType<Stm32OfficialChoice>().Select(x=>x.Value).ToArray();
            Check(!choices.Contains("NVIC_PRIORITYGROUP_0")&&!choices.Contains("NVIC_PRIORITYGROUP_4")&&choices.Contains("NVIC_PRIORITYGROUP_3"),"unrepresentable groups are excluded without clamping USART priority");
            Shot(w,Path.Combine(output,"H723-native-NVIC.png"));
            Priority("NVIC_PRIORITYGROUP_3");Wait(()=>Ioc().GetValueOrDefault("NVIC.PriorityGroup")=="NVIC_PRIORITYGROUP_3","group3 preserves ordinary IRQ range");
            Check(Ioc()["NVIC.USART1_IRQn"].StartsWith("true:2:1")&&Ioc()["NVIC.SysTick_IRQn"].StartsWith("true:7:1"),"new group retains ordinary existing priority and moves default SysTick only");
            ClickButton(w,"校验");Wait(Valid,"real native Validate returned editable workspace");Check(Get("Stm32NvicPriorityGroup").IsEffectivelyEnabled,"validated active editor remains enabled when transaction completes");
            Search("SysTick_IRQn");Check(!(Get("Stm32Irq-SysTick_IRQn") as CheckBox)!.IsEnabled,"core SysTick exception cannot be disabled by arbitrary toggle");
            ClickButton(w,"保存");Pump();
            Check(Stm32IocDocument.Parse(Stm32OfficialProjectStore.Load(file).VerifiedIoc)["NVIC.PriorityGroup"]=="NVIC_PRIORITYGROUP_3","group and flags persisted to native project");
        }finally{type.GetField("dirty",f)?.SetValue(w,false);w.Close();Pump();}
    }
}
