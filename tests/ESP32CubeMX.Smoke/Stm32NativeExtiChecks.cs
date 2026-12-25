using ESP32CubeMX.Core;

internal static class Stm32NativeExtiChecks
{
    internal static int Run()
    {
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new Exception("Static MCU database required."));
        var engine=new Stm32NativeEngine(db);int count=0;
        void Check(bool valid,string detail){if(!valid)throw new Exception(detail);count++;}
        Stm32OfficialProject New(string name)=>engine.Confirm(Stm32OfficialProjectStore.Create(db.Entries.First(e=>e.ReferenceName==name))).Project??throw new Exception(name);
        Stm32PeripheralModeChange Pin(Stm32OfficialProject p,string pad,string value)=>
            engine.Confirm(p,[new(Stm32OfficialActionKind.Pin,pad,value)]);
        foreach(var name in new[]{"STM32F103C8Tx","STM32F407VGTx","STM32H723VGTx","STM32G071RBTx","STM32G474RETx","STM32L476RGTx"})
        {
            var p=New(name);
            var beforeIrq=Stm32IocDocument.Parse(p.VerifiedIoc).Where(k=>k.Key.StartsWith("NVIC.")).OrderBy(k=>k.Key).ToArray();
            // A historical PA10 route exported from CubeMX F407, with the same record form
            // in ST Nucleo board IOC templates on the other ordinary EXTI profiles.
            var a=Pin(p,"PA10","GPIO_EXTI10");Check(a.Succeeded,name+": "+string.Join(";",a.Errors));
            var routed=a.Project!;var v=Stm32IocDocument.Parse(routed.VerifiedIoc);
            Check(v.GetValueOrDefault("PA10.Signal")=="GPXTI10"&&v.GetValueOrDefault("SH.GPXTI10.0")=="GPIO_EXTI10"&&v.GetValueOrDefault("SH.GPXTI10.ConfNb")=="1",name+": canonical IOC");
            Check(Stm32OfficialPinEditing.Assignments(routed).GetValueOrDefault("PA10")=="GPIO_EXTI10",name+": editor readback");
            Check(beforeIrq.SequenceEqual(v.Where(k=>k.Key.StartsWith("NVIC.")).OrderBy(k=>k.Key)),name+": no implicit NVIC");
            var beforeConflict=routed.VerifiedIoc;
            var conflict=Pin(routed,"PB10","GPIO_EXTI10");
            Check(!conflict.Succeeded&&conflict.Errors.Any(e=>e.Contains("PA10"))&&routed.VerifiedIoc==beforeConflict,name+": no line stealing");
            Check(!Pin(routed,"PC1","GPIO_EXTI10").Succeeded,name+": wrong pin bit");
            var edit=engine.Confirm(routed,[new(Stm32OfficialActionKind.GpioParameter,"PA10","GPIO_ModeDefaultEXTI","GPIO_MODE_IT_FALLING")]);
            Check(edit.Succeeded&&Stm32IocDocument.Parse(edit.Project!.VerifiedIoc).GetValueOrDefault("PA10.GPIO_ModeDefaultEXTI")=="GPIO_MODE_IT_FALLING",name+": GPIO edge edit "+string.Join(";",edit.Errors));
            var other=Pin(edit.Project!,"PB9","GPIO_EXTI9");Check(other.Succeeded,name+": independent line");
            var freed=Pin(other.Project!,"PA10","GPIO_Input");Check(freed.Succeeded,name+": free old line");
            var f=Stm32IocDocument.Parse(freed.Project!.VerifiedIoc);
            Check(!f.ContainsKey("SH.GPXTI10.0")&&!f.ContainsKey("SH.GPXTI10.ConfNb")&&!f.ContainsKey("PA10.GPIO_ModeDefaultEXTI")&&f.ContainsKey("SH.GPXTI9.0"),name+": targeted cleanup");
            Check(Pin(freed.Project!,"PB10","GPIO_EXTI10").Succeeded,name+": reuse released line");
            Stm32OfficialPinEditing.SetLocked(other.Project!,"PA10",true);
            Check(!Pin(other.Project!,"PA10","").Succeeded,name+": explicit lock respected");
            Console.WriteLine("PASS native EXTI: "+name);
        }
        var h7=New("STM32H723VGTx");
        var valid=Pin(h7,"PA10","GPIO_EXTI10").Project!;
        var corrupt=Stm32OfficialProjectStore.Create(db.Entries.First(e=>e.ReferenceName=="STM32H723VGTx"));
        corrupt.InitialIoc=valid.VerifiedIoc.Replace("SH.GPXTI10.0=GPIO_EXTI10","SH.GPXTI10.0=GPIO_EXTI9");
        Check(!engine.Confirm(corrupt).Succeeded,"mismatched imported SH line rejected");
        corrupt.InitialIoc=valid.VerifiedIoc.Replace("PA10.Signal=GPXTI10","PA10.Signal=GPIO_EXTI10");
        Check(!engine.Confirm(corrupt).Succeeded,"noncanonical direct route rejected");
        // Verify a real board-manager IOC sample rather than inferring the key format.
        var root=Stm32OfficialDatabase.DiscoverInstallation()!;
        var dir=Path.Combine(root,"db","plugins","boardmanager","boards");
        var board=Directory.EnumerateFiles(dir,"*NUCLEO-H723ZG*AllConfig.ioc").First();
        var vBoard=Stm32IocDocument.Parse(File.ReadAllText(board));
        var pg7=Pin(New("STM32H723ZGTx"),"PG7","GPIO_EXTI7");
        Check(pg7.Succeeded,"H723ZG official board PG7 route");
        var native=Stm32IocDocument.Parse(pg7.Project!.VerifiedIoc);
        foreach(var k in new[]{"PG7.Signal","SH.GPXTI7.ConfNb","SH.GPXTI7.0"})
            Check(native.GetValueOrDefault(k)==vBoard[k],"official board IOC parity: "+k);
        return count;
    }
}
