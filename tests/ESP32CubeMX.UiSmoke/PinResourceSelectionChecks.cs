using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // Isolate actual Avalonia event handlers from CubeMX installation/login/hardware.
    private static void CheckSyntheticPeripheralSelection()
    {
        UiSmokeApp.Start();
        var tmp=Path.Combine(Path.GetTempPath(),"pin-resource-"+Guid.NewGuid().ToString("N"));
        var mcu=Path.Combine(tmp,"db","mcu");
        Directory.CreateDirectory(Path.Combine(mcu,"IP"));
        try
        {
            File.WriteAllText(Path.Combine(mcu,"families.xml"),"<Families />");
            var db=Stm32OfficialDatabase.Open(tmp);
            var entry=new Stm32DeviceEntry("Fixture","Fixture","Fixture","Fixture","Synthetic","Unit","LQFP");
            var device=new Stm32OfficialDevice(entry,"",
                [new("PA9","1","I/O",[new("GPIO","Input,Output",null)])],
                [new("USART","USART1","test",""),new("GPIO","GPIO","test","")],new Dictionary<string,string>());
            var ownerType=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
            var owner=(Window)Activator.CreateInstance(ownerType,db,null)!;
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            ownerType.GetField("device",flags)!.SetValue(owner,device);
            ownerType.GetField("project",flags)!.SetValue(owner,new Stm32OfficialProject());
            // Mount only the real pin page. Showing the owner would start an unrelated Java validation.
            var content=(Control)ownerType.GetMethod("BuildPinConfiguration",flags)!.Invoke(owner,null)!;
            var host=new Window{Width=1400,Height=820,Content=content};
            try {host.Show();Pump();CheckPeripheralSelection(host,device);}
            finally {host.Close();Pump();}
        }
        finally {Directory.Delete(tmp,true);}
    }

    private static void CheckPeripheralSelection(Window w, Stm32OfficialDevice device)
    {
        // Resource and editor must agree after switching through a special-purpose tab.
        var uart=device.Peripherals.FirstOrDefault(ip=>ip.Instance=="USART1");
        var gpio=device.Peripherals.FirstOrDefault(ip=>ip.Name=="GPIO");
        if (uart is not null && gpio is not null)
        {
            var search=(TextBox)(Find(w,"Stm32ResourceSearch")??throw new InvalidOperationException("missing resource filter"));
            void SelectResource(string name)
            {
                search.Text=name;Pump();
                Click(w,Find(w,"Stm32Resource-"+name)??throw new InvalidOperationException("missing resource "+name));
            }
            SelectResource(uart.Instance); SelectResource(gpio.Instance);
            var tabs=(TabControl)(Find(w,"Stm32PinInspector")??throw new InvalidOperationException("missing inspector tabs"));
            Check(tabs.SelectedIndex==0,"GPIO opens the pin inspector");
            tabs.SelectedIndex=1;Pump();
            var titles=Fields(w).OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible).Select(t=>t.Text).ToArray();
            Check(titles.Contains(gpio.Name+" · "+gpio.Instance) && !titles.Contains(uart.Name+" · "+uart.Instance),
                "switching USART1 -> GPIO -> peripheral tab never exposes the stale USART1 editor");
            tabs.SelectedIndex=0;search.Text="";Pump();
        }
    }
}
