using ESP32CubeMX.Core;

internal static class ImportResolveChecks
{
    public static int Run(Stm32OfficialDatabase db)
    {
        var d=db.LoadDevice(db.Entries.Single(e=>e.ReferenceName=="STM32F407VGTx"));
        const string start="Mcu.UserName=STM32F407VGTx\nPA0.GPIO_Label=KEEP\n";
        var resolve=new Stm32OfficialAction(Stm32OfficialActionKind.ClockResolve);
        string Resolve(string text)=>Stm32NativeClock.ApplyAction(db,d,text,resolve);
        string Source(string source,string state)=>start+"RCC.SYSCLKSource=RCC_SYSCLKSOURCE_"+source+"\nRCC.HSEState=RCC_HSE_"+state+"\nRCC.HSE_VALUE=8000000\nRCC.IPParameters=SYSCLKSource,HSEState,HSE_VALUE\n";
        void Reject(string text,string name,string expected){
            try{Resolve(text);}catch(InvalidDataException e) when(e.Message.Contains(expected,StringComparison.OrdinalIgnoreCase)){Console.WriteLine("PASS refuse "+name);return;}
            throw new InvalidDataException("Incorrectly accepted "+name);
        }
        void Valid(string text,string name,decimal hz){
            var result=Resolve(text);
            if(!result.Contains("PA0.GPIO_Label=KEEP")||Stm32NativeClock.InspectFields(db,d,result).GetValueOrDefault("SYSCLKFreq_VALUE")!=hz)
                throw new InvalidDataException("Mismatch on "+name);
            Console.WriteLine("PASS resolve "+name);
        }
        Valid(Source("HSI","OFF"),"unused HSE OFF",16000000);
        Valid(Source("HSE","ON"),"selected HSE ON",8000000);
        Valid(Source("HSE","BYPASS"),"selected HSE BYPASS",8000000);
        var invalid=Source("HSE","OFF");
        Reject(invalid,"selected HSE OFF","HSE_VALUE");
        Reject(start+"RCC.UnsupportedClockFreq_Value=314159\n","unknown imported frequency","UnsupportedClockFreq_Value");
        return 0;
    }
}