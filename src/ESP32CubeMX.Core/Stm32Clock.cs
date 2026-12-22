namespace ESP32CubeMX.Core;

/// <summary>STM32F407 clock limits from the device datasheet and STM32CubeMX RCC rules.</summary>
public static class Stm32Clock
{
    public const double HsiHz=16_000_000, MaxSysClkHz=168_000_000, MaxApb1Hz=42_000_000, MaxApb2Hz=84_000_000;
    public static readonly int[] HseChoices=[8,12,16,20,25];
    public static readonly int[] ApbChoices=[1,2,4,8,16];
    public static readonly int[] AhbChoices=[1,2,4,8,16,64,128,256,512];
    public static readonly int[] PllPChoices=[2,4,6,8];
    private static readonly int[] BaseCpuChoices=[168,120,84,48,24,16];

    public static Stm32ClockResult Calculate(Stm32ClockConfig c)
    {
        var errors=new List<string>();
        string source=(c.Source??"").Trim().ToUpperInvariant();
        if(source is not ("HSI" or "HSE" or "PLL"))errors.Add("SYSCLK 时钟源必须是 HSI、HSE 或 PLL。");
        if(c.HseMHz is <4 or >26)errors.Add("HSE 频率必须在 4–26 MHz 之间。");
        if(!AhbChoices.Contains(c.AhbDiv))errors.Add("AHB 预分频必须是 1/2/4/8/16/64/128/256/512。");
        if(!ApbChoices.Contains(c.Apb1Div))errors.Add("APB1 预分频必须是 1/2/4/8/16。");
        if(!ApbChoices.Contains(c.Apb2Div))errors.Add("APB2 预分频必须是 1/2/4/8/16。");
        if(c.AdcPrescaler is not (2 or 4 or 6 or 8))errors.Add("ADC 预分频必须是 2/4/6/8。");
        string rtc=(c.RtcSource??"None").Trim();
        if(rtc is not ("None" or "LSI" or "LSE" or "HSE"))errors.Add("RTC 时钟源必须是 None、LSI、LSE 或 HSE。");
        if(rtc=="HSE"&&c.RtcHseDivider is <2 or >31)errors.Add("RTC 的 HSE 分频必须在 2–31 之间。");
        double hse=c.HseMHz*1_000_000.0,pllInput=0,vco=0,pllOut=0,pllQ=0,sys=0;
        if(source=="HSI")sys=HsiHz;
        else if(source=="HSE")sys=hse;
        else if(source=="PLL")
        {
            string pllSource=(c.PllSource??"").Trim().ToUpperInvariant();
            double input=pllSource=="HSI"?HsiHz:pllSource=="HSE"?hse:0;
            if(input<=0)errors.Add("PLL 输入源必须是 HSI 或 HSE。");
            if(c.PllM is <2 or >63)errors.Add("PLLM 必须在 2–63 之间。");
            if(c.PllN is <50 or >432)errors.Add("PLLN 必须在 50–432 之间。");
            if(!PllPChoices.Contains(c.PllP))errors.Add("PLLP 必须是 2/4/6/8。");
            if(c.PllQ is <2 or >15)errors.Add("PLLQ 必须在 2–15 之间。");
            if(input>0&&c.PllM>=2)
            {
                pllInput=input/c.PllM;
                if(pllInput<1_000_000||pllInput>2_000_000)errors.Add("PLL 输入分频后的 VCO 输入频率必须在 1–2 MHz 之间。");
                if(c.PllN>=50)
                {
                    vco=pllInput*c.PllN;
                    if(vco<192_000_000||vco>432_000_000)errors.Add("PLL VCO 输出必须在 192–432 MHz 之间。");
                }
                if(PllPChoices.Contains(c.PllP))pllOut=vco/c.PllP;
                if(c.PllQ>=2)pllQ=vco/c.PllQ;
                sys=pllOut;
                if(sys>MaxSysClkHz+1)errors.Add("PLL 输出 SYSCLK 不能超过 168 MHz。");
            }
        }
        if(sys>MaxSysClkHz+1)errors.Add("SYSCLK 不能超过 168 MHz。");
        double hclk=sys/Math.Max(1,c.AhbDiv),apb1=hclk/Math.Max(1,c.Apb1Div),apb2=hclk/Math.Max(1,c.Apb2Div);
        if(sys>0&&hclk>MaxSysClkHz+1)errors.Add("HCLK 不能超过 168 MHz。");
        if(apb1>MaxApb1Hz+1)errors.Add($"APB1 不能超过 42 MHz（当前 {apb1/1e6:0.###} MHz）。");
        if(apb2>MaxApb2Hz+1)errors.Add($"APB2 不能超过 84 MHz（当前 {apb2/1e6:0.###} MHz）。");
        if(apb2>0&&c.AdcPrescaler>0&&apb2/c.AdcPrescaler>36_000_000+1)errors.Add($"ADC 时钟不能超过 36 MHz（当前 {apb2/c.AdcPrescaler/1e6:0.###} MHz）。");
        int latency=sys<=30_000_000?0:sys<=60_000_000?1:sys<=90_000_000?2:sys<=120_000_000?3:sys<=150_000_000?4:5;
        bool valid=errors.Count==0;
        return new(valid,errors,HsiHz,hse,pllInput,vco,pllOut,pllQ,valid?sys:0,valid?hclk:0,valid?apb1:0,valid?apb2:0,
            valid?(c.Apb1Div==1?apb1:apb1*2):0,valid?(c.Apb2Div==1?apb2:apb2*2):0,valid?latency:0,
            source=="PLL",source=="PLL"?(c.PllSource??"").ToUpperInvariant()+" → PLL":source){AdcPrescaler=c.AdcPrescaler};
    }

    /// <summary>Finds a small integer PLL setup for a standard CPU target. Only returns a configuration which passes Calculate.</summary>
    public static bool TryPreset(string source,int hseMhz,int cpuMhz,out Stm32ClockConfig clock)
    {
        source=(source??"").Trim().ToUpperInvariant();clock=new Stm32ClockConfig{HseMHz=hseMhz};
        if(source is not ("HSI" or "HSE")||cpuMhz is <=0 or >168)return false;
        int input=source=="HSI"?16:hseMhz;
        if(cpuMhz==input)
        {
            clock=new Stm32ClockConfig{Source=source,PllSource=source,HseMHz=hseMhz};
            SetBuses(clock,cpuMhz);
            return Calculate(clock).Valid;
        }
        foreach(int p in PllPChoices)
        {
            int vco=cpuMhz*p;if(vco is <192 or >432)continue;
            foreach(int m in Enumerable.Range(2,62).Reverse())
            {
                if(input%m!=0)continue;
                int divided=input/m;if(divided is <1 or >2)continue;
                if(vco%divided!=0)continue;
                int n=vco/divided;if(n is <50 or >432)continue;
                int q=Enumerable.Range(2,14).OrderBy(x=>Math.Abs(vco/(double)x-48)).ThenBy(x=>x).First();
                var candidate=new Stm32ClockConfig{Source="PLL",PllSource=source,HseMHz=hseMhz,PllM=m,PllN=n,PllP=p,PllQ=q};
                SetBuses(candidate,cpuMhz);
                if(Calculate(candidate).Valid){clock=candidate;return true;}
            }
        }
        return false;
    }

    public static Stm32ClockConfig Preset(string source,int hseMhz,int cpuMhz)=>TryPreset(source,hseMhz,cpuMhz,out var clock)?clock:throw new ArgumentException($"不能用 {source} {hseMhz} MHz 生成 {cpuMhz} MHz 的合法 STM32 时钟。");
    public static IReadOnlyList<int> CpuChoices(string source,int hseMhz)
    {
        var values=new List<int>();
        foreach(int mhz in BaseCpuChoices.Concat(new[]{hseMhz}).Distinct().OrderByDescending(v=>v))
            if(TryPreset(source,hseMhz,mhz,out _))values.Add(mhz);
        return values;
    }
    public static int BusMax(int cpuHz,int apbDiv) => cpuHz/apbDiv;
    public static double? RtcHz(Stm32ClockConfig c)=>c.RtcSource switch
    {
        "LSI"=>32_000,"LSE"=>32_768,"HSE"=>c.HseMHz*1_000_000.0/Math.Max(2,c.RtcHseDivider),_=>null
    };
    private static void SetBuses(Stm32ClockConfig clock,int cpuMhz)
    {
        clock.AhbDiv=1;
        clock.Apb1Div=ApbChoices.First(d=>cpuMhz/(double)d<=42);
        clock.Apb2Div=ApbChoices.First(d=>cpuMhz/(double)d<=84);
    }
    public static string Describe(Stm32ClockResult r)
        => $"SYSCLK {r.Rate(r.SysClkHz)} · HCLK {r.Rate(r.HclkHz)} · APB1 {r.Rate(r.Apb1Hz)} / 定时器 {r.Rate(r.Apb1TimerHz)} · APB2 {r.Rate(r.Apb2Hz)} / 定时器 {r.Rate(r.Apb2TimerHz)}";
}
