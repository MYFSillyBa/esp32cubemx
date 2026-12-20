using ESP32CubeMX.Core;

internal static class ClockTreeTests
{
    public static int Run(string sdkPath,string discoveredSdk)
    {
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new Exception("FAIL: "+label);
            Console.WriteLine("PASS: "+label);
            checks++;
        }

        ProjectConfig Project(string target,int mhz,string? sdk=null)=>new()
        {
            Name="clock_test",Target=target,PackageId=PackageCatalog.ForTarget(target).First().Id,
            Framework=ProjectFrameworks.EspIdf,SdkPath=sdk??sdkPath,CpuFrequencyMHz=mhz
        };

        var s3=Project("esp32s3",240);
        var tree=ClockTreeCatalog.Describe(s3);
        Check(tree.Cpu.Hertz==240_000_000 && tree.Cpu.Parent=="PLL" && tree.Cpu.Relation=="÷ 2" && tree.Cpu.Rate=="240 MHz",
            "clock tree reports the current CPU frequency and its divider");
        Check(tree.Sources["XTAL"].Hertz==40_000_000 && tree.Sources["PLL"].Hertz==480_000_000 && tree.Sources["PLL"].Parent=="XTAL"
            && tree.Sources["PLL"].Relation=="× 12","clock tree shows the crystal, PLL multiplier and source chain");
        Check(tree.Sources["APB"] is {Hertz:80_000_000,Parent:"PLL",Relation:"÷ 6"},"clock tree derives the APB bus frequency and divider");
        Check(tree.Rtc.Hertz==136_000 && tree.Rtc.Parent=="RC_SLOW" && tree.Rtc.Approximate,"clock tree shows approximate internal RTC oscillator rate");
        Check(tree.RtcChoices.Count(c=>c.Contains("EXT_CRYS"))==1 && tree.RtcChoices.Count(c=>c.Contains("EXT_OSC"))==1,
            "clock tree lists real RTC clock source choices");

        s3.CpuFrequencyMHz=160;
        var slower=ClockTreeCatalog.Describe(s3);
        Check(slower.Cpu.Hertz==160_000_000 && slower.Cpu.Relation=="÷ 3" && slower.Sources["PLL"].Hertz==480_000_000,
            "changing only the CPU frequency updates the CPU output and divider without changing the PLL");

        var c6=Project("esp32c6",160);
        var c6Choices=ClockTreeCatalog.RtcChoices(c6);
        Check(c6Choices.Contains("CONFIG_RTC_CLK_SRC_INT_RC") && c6Choices.All(c=>!c.Contains("DANGEROUS")&&!c.EndsWith("_ALLOWED")),
            "RTC choices exclude the Kconfig enable flag for the dangerous internal oscillator");

        var rtc=Project("esp32s3",240);
        Check(ClockTreeCatalog.TrySelectRtc(rtc,"CONFIG_RTC_CLK_SRC_EXT_CRYS",out string rtcError)
            && rtcError.Length==0 && rtc.Kconfig.GetValueOrDefault("CONFIG_RTC_CLK_SRC_EXT_CRYS")=="y"
            && rtc.Pins.Any(p=>p.Pin==15&&p.Function==DedicatedPinFunctions.CrystalPlus)
            && rtc.Pins.Any(p=>p.Pin==16&&p.Function==DedicatedPinFunctions.CrystalMinus),
            "selecting external RTC crystal chooses the real crystal pins and sets the matching Kconfig");
        Check(!ConfigValidator.Validate(rtc).Any(d=>d.Severity=="错误"), "clock-tree RTC crystal selection leaves a valid project");
        var crystalTree=ClockTreeCatalog.Describe(rtc);
        Check(crystalTree.RtcChoice=="CONFIG_RTC_CLK_SRC_EXT_CRYS" && crystalTree.Rtc.Hertz==32_768 && crystalTree.Rtc.Parent=="XTAL32K",
            "selected RTC crystal source is reflected in the clock tree frequency");
        Check(!ClockTreeCatalog.TrySelectRtc(rtc,"CONFIG_RTC_CLK_SRC_INT_RC",out string blocked) && blocked.Contains("解除晶振"),
            "RTC source picker refuses to silently remove crystal pin assignments");
        rtc.Pins.RemoveAll(p=>DedicatedPinFunctions.IsCrystal(p.Function));
        Check(ClockTreeCatalog.TrySelectRtc(rtc,"CONFIG_RTC_CLK_SRC_INT_RC",out _) && rtc.Kconfig.GetValueOrDefault("CONFIG_RTC_CLK_SRC_INT_RC")=="y"
            && !rtc.Kconfig.Keys.Any(k=>k=="CONFIG_RTC_CLK_SRC_EXT_CRYS"),
            "after removing the crystal pins the RTC source can be switched explicitly");

        var esp32=Project("esp32",240);
        Check(ClockTreeCatalog.XtalChoices(esp32).Contains("CONFIG_XTAL_FREQ_26")
            && ClockTreeCatalog.TrySelectXtal(esp32,"CONFIG_XTAL_FREQ_26",out _)
            && ClockTreeCatalog.Describe(esp32).Sources["XTAL"].Hertz==26_000_000,
            "main crystal selection updates the displayed crystal frequency");
        var c2=Project("esp32c2",40);
        Check(!ClockTreeCatalog.TrySelectXtal(c2,"CONFIG_XTAL_FREQ_26",out string xtalError) && xtalError.Contains("26 MHz"),
            "impossible crystal/CPU frequency combination is rejected before applying");

        var uart=Project("esp32s3",240);
        uart.Peripherals.Add(new(){Kind="UART",Instance="UART1"});
        var branches=ClockTreeCatalog.Describe(uart).Branches;
        Check(branches.Single(b=>b.Peripheral.Instance=="UART1") is {Enabled:true,Source:"APB",SourceHz:80_000_000},
            "enabled UART branch uses the real default clock source from the SDK data");
        uart.Peripherals[0].ClockSource="UART_SCLK_XTAL";
        var changed=ClockTreeCatalog.Describe(uart).Branches.Single(b=>b.Peripheral.Instance=="UART1");
        Check(changed.Selected=="UART_SCLK_XTAL" && changed.Source=="XTAL" && changed.SourceHz==40_000_000,
            "explicit peripheral clock source is resolved to its real source and frequency");
        Check(ClockTreeCatalog.Describe(uart,true).Branches.Any(b=>!b.Enabled&&b.Peripheral.Instance=="I2C0"),
            "disabled peripheral clock branches can be listed for an overview");
        Check(ClockCatalog.Options(uart,"SPI").Contains("SPI_CLK_SRC_APB"),"SPI clock choices are available from the embedded SDK data");
        var spi=Project("esp32s3",240);
        spi.Peripherals.Add(new(){Kind="SPI",Instance="SPI2",ClockSource="SPI_CLK_SRC_XTAL"});
        var spiSource=ProjectGenerator.Render(spi)["components/esp32mx_config/esp32mx.c"];
        Check(spiSource.Contains(".clock_source = SPI_CLK_SRC_XTAL"),"SPI host clock source is emitted into the generated device configuration");
        spi.Peripherals[0].Parameters["Role"]="1";
        Check(ConfigValidator.Validate(spi).Any(d=>d.Severity=="错误"&&d.Message.Contains("外部 SCLK")),
            "SPI slave with an internal clock source is rejected by validation");

        var discovered=Project("esp32s3",240,discoveredSdk);
        var discoveredTree=ClockTreeCatalog.Describe(discovered);
        Check(discoveredTree.Cpu.Hertz==240_000_000 && discoveredTree.Sources["APB"].Hertz==80_000_000,
            "clock tree uses the installed/selected SDK definitions when available");
        try
        {
            foreach(string target in ChipCatalog.All.Select(c=>c.Target))
            {
                var chip=ChipCatalog.Get(target);
                var model=ClockTreeCatalog.Describe(Project(target,chip.CpuFrequenciesMHz.Max()));
                if(model.Cpu.Hertz!=chip.CpuFrequenciesMHz.Max()*1e6)throw new Exception(target+" CPU rate");
                if(!model.Sources.ContainsKey("CPU")||model.Sources.Count<3)throw new Exception(target+" sources");
            }
            Check(true,"clock tree describes CPU and source relationships for every supported ESP32 target");
        }
        catch(Exception ex)
        {
            Check(false,"clock tree describes CPU and source relationships for every supported ESP32 target: "+ex.Message);
        }
        return checks;
    }
}
