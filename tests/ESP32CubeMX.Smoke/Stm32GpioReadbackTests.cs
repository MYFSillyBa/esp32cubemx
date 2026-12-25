using ESP32CubeMX.Core;

internal static class Stm32GpioReadbackTests
{
    public static void Run(Action<bool,string> check)
    {
        Stm32IocParserTests.Run(check);
        Stm32OfficialAction Set(string field,string value) =>
            new(Stm32OfficialActionKind.GpioParameter,"PA9",field,value);
        var high = Set("PinState","GPIO_PIN_SET");
        var pull = Set("GPIO_PuPd","GPIO_PULLUP");
        var low = Set("PinState","GPIO_PIN_RESET");
        const string pad = "Mcu.PinsNb=1\nMcu.Pin0=PA9\nPA9.Signal=GPIO_Output\n";
        const string saved = pad+"PA9.PinState=GPIO_PIN_RESET\nPA9.GPIO_PuPd=GPIO_NOPULL\n";
        IReadOnlyList<string> Errors(Stm32OfficialAction[] actions, string text=saved, Func<string,string,string,string?>? defaults=null) =>
            Stm32GpioReadback.Check(actions,text,Stm32IocDocument.Parse(text),defaults);
        var mismatch = Errors([high,pull]);
        check(mismatch.Count==2 && mismatch.Any(s=>s.Contains("PA9.PinState")) && mismatch.Any(s=>s.Contains("PA9.GPIO_PuPd")),
            "ordinary pin output and pull mismatches both reject an official snapshot");
        check(Errors([high,low]).Count==0 && Errors([high,low],pad+"PA9.PinState=GPIO_PIN_SET\n").Count==1,
            "only the final request for each pin field is compared");
        var reset = new Stm32OfficialAction(Stm32OfficialActionKind.Pin,"PA9","");
        var release = new Stm32OfficialAction(Stm32OfficialActionKind.ClearPinout);
        check(Errors([high,reset], "").Count==0 && Errors([high,release],"").Count==0 &&
              Errors([high,reset,pull]).Count==1, "per-pin reset/global clear drop stale work, not later writes");
        check(Errors([high],"Mcu.PinsNb=0\nMcu.Pin0=PA9\nPA9.Signal=GPIO_Output\nPA9.PinState=GPIO_PIN_SET\n").Count==1,
            "orphaned GPIO keys on an inactive pin are not evidence of a successful write");
        string? Defaults(string p,string s,string k)=>p=="PA9"&&s=="GPIO_Output"&&k=="PinState"?"GPIO_PIN_RESET":null;
        check(Errors([low],pad,Defaults).Count==0 && Errors([high],pad,Defaults).Count==1 &&
              Errors([low],pad).Count==1 && Errors([high],saved,(_,_,_)=>"GPIO_PIN_SET").Count==1,
            "only a known omitted default matches; a contradictory explicit readback always wins");
        check(Errors([new(Stm32OfficialActionKind.GpioParameter,"PA9 [PA11]","PinState","GPIO_PIN_SET")],"").Count==0,
            "the ordinary comparator does not reinterpret a noncanonical physical pad as PA9");
    }
}
