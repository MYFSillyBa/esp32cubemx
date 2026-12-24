using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ESP32CubeMX.Core;

internal static class Stm32ClockGenerateTests
{
    // Opt-in real official generation check. Fixtures and generated vendor files stay outside the repository.
    public static async Task<int> RunOfficialAsync(string output,string fixture,string firmwarePath)
    {
        string seed=Path.GetFullPath(fixture), fw=Path.GetFullPath(firmwarePath), target=Path.Combine(output,"h743-clock-generated-"+Guid.NewGuid().ToString("N"));
        int checks=0; var failures=new List<string>();
        void Check(bool ok,string message){Console.WriteLine((ok?"PASS: ":"FAIL: ")+message);if(ok)++checks;else failures.Add(message);}
        void Need(bool ok,string message){Check(ok,message);if(!ok)throw new InvalidOperationException(message);}
        string Digest(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
        var seedHash=Digest(File.ReadAllBytes(seed));
        var original=Stm32OfficialProjectStore.Load(seed);
        Need(original.DeviceId=="STM32H743VIHx"&&original.Actions.Count==0&&original.Toolchain=="CMake"&&original.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(original),"exact previously verified H743 clock fixture and clean action history");
        Need(Directory.Exists(fw)&&File.Exists(Path.Combine(fw,"Drivers","STM32H7xx_HAL_Driver","Src","stm32h7xx_hal_rcc.c"))&&File.Exists(Path.Combine(fw,"Drivers","CMSIS","Device","ST","STM32H7xx","Include","stm32h743xx.h")),"existing local official H7 HAL/CMSIS firmware is available");
        Need(!Directory.Exists(target)&&!File.Exists(target),"generation target is a new isolated folder");
        var expected=new Dictionary<string,string>{["DIVM1"]="8",["DIVN1"]="50",["DIVQ1"]="4",["DIVR1"]="8",["PLLFRACN"]="4096",["SYSCLKSource"]="RCC_SYSCLKSOURCE_PLLCLK",["HPRE"]="RCC_HCLK_DIV2",["D2PPRE1"]="RCC_APB1_DIV2",["D2PPRE2"]="RCC_APB2_DIV4",["VCOInput1Freq_Value"]="8000000",["VCO1OutputFreq_Value"]="404000000",["DIVP1Freq_Value"]="202000000",["DIVQ1Freq_Value"]="101000000",["DIVR1Freq_Value"]="50500000",["SYSCLKFreq_VALUE"]="202000000",["CpuClockFreq_Value"]="202000000",["HCLKFreq_Value"]="101000000",["APB1Freq_Value"]="50500000",["APB2Freq_Value"]="25250000",["Tim1OutputFreq_Value"]="101000000",["Tim2OutputFreq_Value"]="50500000",["USART16Freq_Value"]="25250000",["USART234578Freq_Value"]="50500000",["SPI123Freq_Value"]="101000000",["SPI45Freq_Value"]="25250000"};
        var saved=Stm32IocDocument.Parse(original.VerifiedIoc);
        foreach(var (key,value) in expected)Need(saved.TryGetValue("RCC."+key,out var actual)&&actual==value,"original IOC "+key+"="+value);
        var project=Stm32OfficialProjectStore.Clone(original);
        project.FirmwarePath=fw; // Official UI/CLI firmware folder parameter; no edits to original fixture or installation.
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("CubeMX not installed"));
        var engine=new Stm32NativeEngine(db);
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        string last=""; bool download=false;
        void Progress(string line){
         if(line.Contains("Downloading",StringComparison.OrdinalIgnoreCase)&&line.Contains("firmware",StringComparison.OrdinalIgnoreCase)){download=true;cts.Cancel();}
         if(line.Contains("config load",StringComparison.OrdinalIgnoreCase)||line.Contains("project ",StringComparison.OrdinalIgnoreCase)||line.Contains("generate",StringComparison.OrdinalIgnoreCase)||line.Contains("firmware",StringComparison.OrdinalIgnoreCase)||line.Contains("Error",StringComparison.OrdinalIgnoreCase)){
           if(line!=last) Console.WriteLine("CUBEMX: "+line);last=line;
         }
        }
        var timer=System.Diagnostics.Stopwatch.StartNew();
        Stm32OfficialRun run;
        try{run=await engine.GenerateAsync(project,target,Progress,cts.Token);}catch(OperationCanceledException){Console.WriteLine("CANCELLED: timeout or attempted firmware download = "+download);throw;}
        Console.WriteLine("Generation elapsed: "+timer.Elapsed.TotalSeconds.ToString("F3",CultureInfo.InvariantCulture)+" seconds");
        File.WriteAllText(target+".generation.log",run.Log);
        if(!run.Succeeded)Console.WriteLine("ERRORS: "+string.Join(" | ",run.Errors));
        Need(run.Succeeded,"actual STM32CubeMX generated the H743 CMake project");
        Check(Digest(File.ReadAllBytes(seed))==seedHash,"seed project has not been changed");
        var validated=Stm32IocDocument.Parse(run.Ioc);
        foreach(var (key,value) in expected)Check(validated.TryGetValue("RCC."+key,out var actual)&&actual==value,"revalidated generated IOC "+key+"="+value+(actual==value?"":" (observed "+actual+")"));
        Check(Directory.EnumerateFiles(target,"CMakeLists.txt",SearchOption.AllDirectories).Any(),"real CMakeLists.txt exists");
        var stmx=Stm32OfficialProjectStore.Load(Path.Combine(target,project.Name+".stmx"));
        Check(stmx.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(stmx)&&stmx.VerifiedIoc==run.Ioc,"generated .stmx has the same verified IOC/revision");
        Check(File.ReadAllText(Path.Combine(target,project.Name+".ioc"))==run.Ioc,"exported .ioc is the same validated snapshot");
        var mains=Directory.EnumerateFiles(target,"main.c",SearchOption.AllDirectories).Where(p=>!p.Contains(Path.DirectorySeparatorChar+"Drivers"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)).ToArray();
        Need(mains.Length==1,"one generated application main.c (excluding firmware libraries)");
        var text=File.ReadAllText(mains.Single());
        var definition=Regex.Match(text,@"\bvoid\s+SystemClock_Config\s*\(\s*void\s*\)\s*\{");
        Need(definition.Success,"generated application defines SystemClock_Config");
        int start=definition.Index+definition.Length, end=start, depth=1;
        for(;end<text.Length&&depth>0;end++) {if(text[end]=='{')depth++;if(text[end]=='}')depth--;}
        Need(depth==0,"complete generated SystemClock_Config body parsed");
        string body=text[start..(end-1)];
        string? Assigned(string field){var m=Regex.Match(body,@"\b"+Regex.Escape(field)+@"\s*=\s*([^;]+?)\s*;");return m.Success?m.Groups[1].Value.Trim():null;}
        void Eq(string field,string value){string? got=Assigned(field);Check(got==value,"actual generated C "+field+" = "+value+(got==value?"":" (observed "+got+")"));}
        var cExpected=new Dictionary<string,string>{
         ["RCC_OscInitStruct.PLL.PLLState"]="RCC_PLL_ON",["RCC_OscInitStruct.PLL.PLLSource"]="RCC_PLLSOURCE_HSI",["RCC_OscInitStruct.PLL.PLLM"]="8",["RCC_OscInitStruct.PLL.PLLN"]="50",["RCC_OscInitStruct.PLL.PLLP"]="2",["RCC_OscInitStruct.PLL.PLLQ"]="4",["RCC_OscInitStruct.PLL.PLLR"]="8",["RCC_OscInitStruct.PLL.PLLFRACN"]="4096",["RCC_ClkInitStruct.SYSCLKSource"]="RCC_SYSCLKSOURCE_PLLCLK",["RCC_ClkInitStruct.SYSCLKDivider"]="RCC_SYSCLK_DIV1",["RCC_ClkInitStruct.AHBCLKDivider"]="RCC_HCLK_DIV2",["RCC_ClkInitStruct.APB1CLKDivider"]="RCC_APB1_DIV2",["RCC_ClkInitStruct.APB2CLKDivider"]="RCC_APB2_DIV4",["RCC_ClkInitStruct.APB3CLKDivider"]="RCC_APB3_DIV1",["RCC_ClkInitStruct.APB4CLKDivider"]="RCC_APB4_DIV1"};
        foreach(var(field,value)in cExpected)Eq(field,value);
        var hsi=Assigned("RCC_OscInitStruct.HSIState");Check(hsi is "RCC_HSI_DIV1" or "RCC_HSI_ON","actual oscillator is on without dividing the confirmed 64MHz HSI: "+hsi);
        Check(Regex.IsMatch(body,@"HAL_RCC_OscConfig\s*\(\s*&RCC_OscInitStruct\s*\)")&&Regex.IsMatch(body,@"HAL_RCC_ClockConfig\s*\(\s*&RCC_ClkInitStruct\s*,"),"generated oscillator and clock configuration calls use these structures");
        // Recompute effective frequencies from generated C values independently from IOC.
        if(cExpected.All(k=>Assigned(k.Key)==k.Value)){double N(string name)=>double.Parse(Assigned("RCC_OscInitStruct.PLL."+name)!,CultureInfo.InvariantCulture);double vco=64_000_000d/N("PLLM")*(N("PLLN")+N("PLLFRACN")/8192d);double sys=vco/N("PLLP"),hclk=sys/2,apb1=hclk/2,apb2=hclk/4;Check(vco==404_000_000&&sys==202_000_000&&hclk==101_000_000&&apb1==50_500_000&&apb2==25_250_000,"independent generated C arithmetic agrees: VCO404/SYS202/HCLK101/APB1 50.5/APB2 25.25 MHz");}
        Console.WriteLine($"RESULT: {checks} passed / {failures.Count} failed; generated folder: {target}");
        if(failures.Count!=0)throw new InvalidOperationException(string.Join("; ",failures));
        return checks;
    }
}
