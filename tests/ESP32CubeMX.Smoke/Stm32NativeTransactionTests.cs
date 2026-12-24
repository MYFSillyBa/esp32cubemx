using System.Diagnostics;
using ESP32CubeMX.Core;

internal static class Stm32NativeTransactionTests
{
    internal static async Task<int> Run()
    {
        var installation=Stm32OfficialDatabase.DiscoverInstallation()??throw new Exception("Static DB not installed");
        var db=Stm32OfficialDatabase.Open(installation);var engine=new Stm32NativeEngine(db);
        int n=0;
        void Check(bool v,string s){if(!v)throw new Exception("FAIL: "+s);Console.WriteLine("PASS "+s);n++;}
        Stm32OfficialProject New(string reference)
        {
            var e=db.Entries.First(x=>x.ReferenceName==reference);var s=Stopwatch.StartNew();
            var r=engine.Confirm(Stm32OfficialProjectStore.Create(e));
            Check(r.Succeeded,"native open "+reference+" "+s.Elapsed.TotalMilliseconds.ToString("F2")+"ms "+string.Join(",",r.Errors));return r.Project!;
        }
        Stm32OfficialProject Change(Stm32OfficialProject p,string ip,string mode)
        {
            var s=Stopwatch.StartNew();var r=engine.ChangePeripheralModeAsync(p,ip,mode).GetAwaiter().GetResult();
            Check(r.Succeeded,ip+" "+mode+" "+s.Elapsed.TotalMilliseconds.ToString("F2")+"ms "+string.Join(",",r.Errors));return r.Project!;
        }
        Stm32OfficialProject Pin(Stm32OfficialProject p,string name,string signal,string label="")
        {
            var edits=new List<Stm32OfficialAction>{new(Stm32OfficialActionKind.Pin,name,signal)};
            if(label.Length>0)edits.Add(new(Stm32OfficialActionKind.GpioParameter,name,"GPIO_Label",label));
            var s=Stopwatch.StartNew();var r=engine.Confirm(p,edits);Check(r.Succeeded,"native pin "+name+" "+s.Elapsed.TotalMilliseconds.ToString("F2")+"ms "+string.Join(",",r.Errors));return r.Project!;
        }
        void PinIs(Stm32OfficialProject p,string name,string value){Check(Stm32OfficialPinEditing.Assignments(p).Any(x=>x.Key.StartsWith(name,StringComparison.Ordinal)&&x.Value==value),name+"="+value);}
        var f=New("STM32F407VGTx");Check(f.ValidationSource=="Native"&&f.VerifiedIoc==f.InitialIoc&&f.Actions.Count==0,"local provenance");
        f=Change(f,"USART1","Asynchronous");PinIs(f,"PA9","USART1_TX");PinIs(f,"PA10","USART1_RX");
        var old=f.VerifiedIoc;var no=await engine.ChangePeripheralModeAsync(f,"USART1","Unknown");Check(!no.Succeeded&&f.VerifiedIoc==old,"unknown rejected unchanged");
        var locked=Pin(New("STM32F407VGTx"),"PA9","GPIO_Output","KEEP");Stm32OfficialPinEditing.SetLocked(locked,"PA9",true);
        locked=Pin(locked,"PA10","GPIO_Output");Stm32OfficialPinEditing.SetLocked(locked,"PA10",true);
        locked=Change(locked,"USART1","Asynchronous");PinIs(locked,"PA9","GPIO_Output");PinIs(locked,"PB6","USART1_TX");PinIs(locked,"PB7","USART1_RX");Check(Stm32OfficialPinEditing.Parameter(locked,"PA9","GPIO_Label")=="KEEP","label preserved");
        var r=await engine.ChangePeripheralModeAsync(locked,"USART1",null);Check(r.Succeeded,"native disable:"+string.Join(";",r.Errors));Check(!Stm32OfficialPinEditing.Assignments(r.Project!).Values.Contains("USART1_TX"),"native disable removed only owned pins");PinIs(r.Project!,"PA9","GPIO_Output");
        var fSpi=Change(New("STM32F407VGTx"),"SPI1","Full_Duplex_Master");
        PinIs(fSpi,"PA5","SPI1_SCK");PinIs(fSpi,"PA6","SPI1_MISO");PinIs(fSpi,"PA7","SPI1_MOSI");
        var fI2c=Change(New("STM32F407VGTx"),"I2C1","I2C");PinIs(fI2c,"PB6","I2C1_SCL");PinIs(fI2c,"PB7","I2C1_SDA");
        var hRcc=Change(New("STM32H723VGTx"),"RCC","HSE-External-Oscillator");
        PinIs(hRcc,"PH0","RCC_OSC_IN");PinIs(hRcc,"PH1","RCC_OSC_OUT");
        var lse=await engine.ChangePeripheralModeAsync(hRcc,"RCC","LSE-External-Oscillator");
        Check(lse.Succeeded,"independent LSE "+string.Join(",",lse.Errors));PinIs(lse.Project!,"PH0","RCC_OSC_IN");PinIs(lse.Project!,"PC14","RCC_OSC32_IN");
        var t=Change(New("STM32F407VGTx"),"TIM2","Internal");
        PinIs(t,"VP_TIM2_VS_ClockSourceINT","TIM2_VS_ClockSourceINT");
        t=Change(t,"TIM2","PWM Generation1 CH1");PinIs(t,"PA0","S_TIM2_CH1_ETR");
        PinIs(t,"VP_TIM2_VS_ClockSourceINT","TIM2_VS_ClockSourceINT");
        var tv=Stm32IocDocument.Parse(t.VerifiedIoc);Check(tv.GetValueOrDefault("SH.S_TIM2_CH1_ETR.0")=="TIM2_CH1,PWM Generation1 CH1","TIM2 exact shared group");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(t,"TIM2").Contains("Internal")&&Stm32OfficialPeripheralEditing.ActiveModes(t,"TIM2").Contains("PWM Generation1 CH1"),"separate timer modes retained");
        var stopped=await engine.ChangePeripheralModeAsync(t,"TIM2",null);
        Check(stopped.Succeeded,"TIM2 disable:"+string.Join(";",stopped.Errors));
        Check(!Stm32OfficialPinEditing.Assignments(stopped.Project!).ContainsKey("VP_TIM2_VS_ClockSourceINT"),"timer disable removes own virtual pin");
        // Preserve imported, indexed attributes and old validated snapshots rather than replaying commands.
        var legacy=Stm32OfficialProjectStore.Create(db.Entries.First(x=>x.ReferenceName=="STM32F407VGTx"));
        legacy.InitialIoc="Mcu.UserName=STM32F407VGTx\nMcu.Package=LQFP100\nMcu.IP0=NVIC\nMcu.Pin0=PA9\nMcu.Pin0.Signal=GPIO_Output\nMcu.Pin0.CustomWitness=keep\n";
        var imported=engine.Confirm(legacy);Check(imported.Succeeded,"old IOC without counts accepted structurally:"+string.Join(";",imported.Errors));
        var iv=Stm32IocDocument.Parse(imported.Project!.VerifiedIoc);
        Check(iv.GetValueOrDefault("Mcu.Pin0.CustomWitness")=="keep"&&iv.GetValueOrDefault("Mcu.Pin0")=="PA9","per-index data migrated by exact pin identity");
        Check(Stm32OfficialPinEditing.Assignments(imported.Project!).GetValueOrDefault("PA9")=="GPIO_Output","legacy indexed Signal preserved");
        legacy.VerifiedIoc=imported.Project!.VerifiedIoc;legacy.Actions.Add(new(Stm32OfficialActionKind.Mode,"UNKNOWN","prior external action"));legacy.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(legacy);
        var migrated=engine.Confirm(legacy);Check(migrated.Succeeded&&migrated.Project!.Actions.Count==0&&Stm32OfficialPinEditing.Assignments(migrated.Project).GetValueOrDefault("PA9")=="GPIO_Output","historical current snapshot preserved without replaying prior actions");
        var unknown=await engine.ChangePeripheralModeAsync(imported.Project!,"NVIC",null);Check(!unknown.Succeeded,"unknown pinless system disable rejected");
        var dbg=New("STM32F103C8Tx");
        var debug=await engine.ChangePeripheralGroupAsync(dbg,"SYS","Debug","Serial_Wire");
        Check(debug.Succeeded,"F103 SYS Debug SWD enabled without removing independent SysTick IRQ:"+string.Join(";",debug.Errors));
        PinIs(debug.Project!,"PA13","SYS_JTMS-SWDIO");PinIs(debug.Project!,"PA14","SYS_JTCK-SWCLK");
        Check(Stm32OfficialPinEditing.Assignments(debug.Project!).ContainsKey("VP_SYS_VS_Systick"),"SysTick timebase survives F103 debug edit");
        var h=New("STM32H723VGTx");h=Pin(h,"PA0","GPIO_Input","KEEP");Stm32OfficialPinEditing.SetLocked(h,"PA0",true);
        var sw=Stopwatch.StartNew();var batch=await engine.ChangePeripheralModesAsync(h,[new("FDCAN1","FDCAN_Activate"),new("FDCAN2","FDCAN_Activate")]);Check(batch.Succeeded,"H723 two FDCAN "+sw.Elapsed.TotalMilliseconds.ToString("F2")+"ms "+string.Join(";",batch.Errors));
        PinIs(batch.Project!,"PA11","FDCAN1_RX");PinIs(batch.Project!,"PA12","FDCAN1_TX");PinIs(batch.Project!,"PB12","FDCAN2_RX");PinIs(batch.Project!,"PB13","FDCAN2_TX");
        Check(Stm32OfficialPinEditing.Parameter(batch.Project!,"PA0","GPIO_Label")=="KEEP","H723 manual label preserved");
        var g=New("STM32G474RETx");g=Change(g,"USART1","Asynchronous");PinIs(g,"PC4","USART1_TX");PinIs(g,"PC5","USART1_RX");
        return n;
    }
}
