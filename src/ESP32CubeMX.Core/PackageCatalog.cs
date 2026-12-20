using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record PhysicalPin(int Number, string Name, int? Gpio, string Category, int Side, int Order, PadGeometry? Land = null, IReadOnlyList<PadGeometry>? Lands = null)
{
    public bool IsExposedGpio => Gpio.HasValue && Category == "GPIO";
}

public sealed record DevicePackage(string Id, string Target, string Name, string PackageType, int[] SideCounts,
    IReadOnlyList<PhysicalPin> Pins, PackageGeometry? ImportedGeometry = null, string Documentation = "", string Source = "",
    int IntegratedFlashMb = 0, int IntegratedPsramMb = 0, bool OctalMemoryRequired = false, bool OctalFlashRequired = false)
{
    public bool IsModule => PackageType == "Module";
    public bool HasVerifiedGeometry => PackageType != "未核实";
    public bool HasVerifiedPinout => Pins.Any(p=>p.IsExposedGpio);
    public PackageGeometry Geometry => ImportedGeometry ?? PackageCatalog.Geometry(Id);
    public override string ToString() => $"{Name}  ·  {PackageType}";

    // The origin is the upper-left of the nominal package body, in millimetres.
    public PadGeometry GetPadGeometry(PhysicalPin pin)
    {
        if (pin.Land is not null) return pin.Land;
        var g=Geometry;
        if(pin.Side==4)return new(g.WidthMm/2,g.HeightMm/2,g.ExposedPadMm,g.ExposedPadMm);
        double firstX=(g.WidthMm-(SideCounts[pin.Side]-1)*g.PitchMm)/2;
        double firstY=IsModule?g.FirstSidePinMm:(g.HeightMm-(SideCounts[pin.Side]-1)*g.PitchMm)/2;
        return pin.Side switch
        {
            0=>new(g.InsetMm,firstY+pin.Order*g.PitchMm,g.LandLengthMm,g.LandWidthMm),
            1=>new(firstX+pin.Order*g.PitchMm,g.HeightMm-g.InsetMm,g.LandWidthMm,g.LandLengthMm),
            2=>new(g.WidthMm-g.InsetMm,firstY+(SideCounts[pin.Side]-1-pin.Order)*g.PitchMm,g.LandLengthMm,g.LandWidthMm),
            _=>new(firstX+(SideCounts[pin.Side]-1-pin.Order)*g.PitchMm,g.InsetMm,g.LandWidthMm,g.LandLengthMm)
        };
    }
}

public sealed record PackageGeometry(double WidthMm,double HeightMm,double PitchMm,double LandLengthMm,
    double LandWidthMm,double InsetMm,double ExposedPadMm,double AntennaMm=0,double FirstSidePinMm=0);
public sealed record PadGeometry(double Xmm,double Ymm,double WidthMm,double HeightMm);

public static class PackageCatalog
{
    // Pin names and numbering from Espressif KiCad library d5b68fd and official datasheets.
    // Side order: left top-to-bottom, bottom left-to-right, right bottom-to-top, top right-to-left.
    // A colon identifies a multiplexed GPIO when the dedicated pad name differs.
    private static IReadOnlyList<DevicePackage> BuiltIn { get; } =
    [
        Q("esp32-qfn48","esp32","ESP32-D0WD-V3",48,
            "VDDA LNA_IN VDD3P3 VDD3P3 SENSOR_VP:36 SENSOR_CAPP:37 SENSOR_CAPN:38 SENSOR_VN:39 CHIP_PU VDET_1:34 VDET_2:35 32K_XP:32 " +
            "32K_XN:33 GPIO25 GPIO26 GPIO27 MTMS:14 MTDI:12 VDD3P3_RTC MTCK:13 MTDO:15 GPIO2 GPIO0 GPIO4 " +
            "GPIO16 VDD_SDIO GPIO17 SD_DATA2:9 SD_DATA3:10 SD_CMD:11 SD_CLK:6 SD_DATA0:7 SD_DATA1:8 GPIO5 GPIO18 GPIO23 " +
            "VDD3P3_CPU GPIO19 GPIO22 U0RXD:3 U0TXD:1 GPIO21 VDDA XTAL_N XTAL_P VDDA CAP2 CAP1 GND"),
        Q("esp32-qfn48-6mm","esp32","ESP32-D0WDQ6",48,
            "VDDA LNA_IN VDD3P3 VDD3P3 SENSOR_VP:36 SENSOR_CAPP:37 SENSOR_CAPN:38 SENSOR_VN:39 CHIP_PU VDET_1:34 VDET_2:35 32K_XP:32 " +
            "32K_XN:33 GPIO25 GPIO26 GPIO27 MTMS:14 MTDI:12 VDD3P3_RTC MTCK:13 MTDO:15 GPIO2 GPIO0 GPIO4 " +
            "GPIO16 VDD_SDIO GPIO17 SD_DATA2:9 SD_DATA3:10 SD_CMD:11 SD_CLK:6 SD_DATA0:7 SD_DATA1:8 GPIO5 GPIO18 GPIO23 " +
            "VDD3P3_CPU GPIO19 GPIO22 U0RXD:3 U0TXD:1 GPIO21 VDDA XTAL_N XTAL_P VDDA CAP2 CAP1 GND"),
        Q("esp32s2-qfn56","esp32s2","ESP32-S2",56,
            "VDDA LNA_IN VDD3P3 VDD3P3 GPIO0 GPIO1 GPIO2 GPIO3 GPIO4 GPIO5 GPIO6 GPIO7 GPIO8 GPIO9 " +
            "GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 VDD3P3_RTC GPIO15 GPIO16 GPIO17 GPIO18 GPIO19 GPIO20 VDD3P3_RTC_IO GPIO21 " +
            "SPI_CS1:26 VDD_SPI SPIHD:27 SPIWP:28 SPICS0:29 SPICLK:30 SPIQ:31 SPID:32 GPIO33 GPIO34 GPIO35 GPIO36 GPIO37 GPIO38 " +
            "MTCK:39 MTDO:40 VDD3P3_CPU MTDI:41 MTMS:42 U0TXD:43 U0RXD:44 GPIO45 VDDA XTAL_N XTAL_P VDDA GPIO46 CHIP_PU GND"),
        Q("esp32s3-qfn56","esp32s3","ESP32-S3",56,
            "LNA_IN VDD3P3 VDD3P3 CHIP_PU GPIO0 GPIO1 GPIO2 GPIO3 GPIO4 GPIO5 GPIO6 GPIO7 GPIO8 GPIO9 " +
            "GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 VDD3P3_RTC XTAL_32K_P:15 XTAL_32K_N:16 GPIO17 GPIO18 GPIO19 GPIO20 GPIO21 SPICS1:26 " +
            "VDD_SPI SPIHD:27 SPIWP:28 SPICS0:29 SPICLK:30 SPIQ:31 SPID:32 SPICLK_N:48 SPICLK_P:47 GPIO33 GPIO34 GPIO35 GPIO36 GPIO37 " +
            "GPIO38 MTCK:39 MTDO:40 VDD3P3_CPU MTDI:41 MTMS:42 U0TXD:43 U0RXD:44 GPIO45 GPIO46 XTAL_N XTAL_P VDDA VDDA GND"),
        Q("esp32c2-qfn24","esp32c2","ESP8684",24,
            "ANT VDDA3P3 VDDA3P3 GPIO0 GPIO1 GPIO2 CHIP_EN GPIO3 MTMS:4 MTDI:5 VDD3P3_RTC MTCK:6 " +
            "MTDO:7 GPIO8 GPIO9 GPIO10 VDD3P3_CPU GPIO18 U0RXD:19 U0TXD:20 VDDA XTAL_N XTAL_P VDDA GND"),
        Q("esp32c3-qfn32","esp32c3","ESP32-C3",32,
            "LNA_IN VDD3P3 VDD3P3 XTAL_32K_P:0 XTAL_32K_N:1 GPIO2 CHIP_EN GPIO3 MTMS:4 MTDI:5 VDD3P3_RTC MTCK:6 MTDO:7 GPIO8 GPIO9 GPIO10 " +
            "VDD3P3_CPU VDD_SPI:11 SPIHD:12 SPIWP:13 SPICS0:14 SPICLK:15 SPID:16 SPIQ:17 GPIO18 GPIO19 U0RXD:20 U0TXD:21 XTAL_N XTAL_P VDDA VDDA GND"),
        Q("esp32c5-qfn48","esp32c5","ESP32-C5",48,
            "VDDA6 GND VDDA7 XTAL_N XTAL_P VDDA8 CHIP_PU VDDPST1 GPIO0 GPIO1 MTMS:2 MTDI:3 " +
            "MTCK:4 MTDO:5 GPIO6 GPIO7 GPIO8 GPIO9 GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 VDDPST2 " +
            "GPIO15 GPIO16 GPIO17 GPIO18 GPIO19 GPIO20 GPIO21 GPIO22 GPIO23 GPIO24 GPIO25 GPIO26 " +
            "GPIO27 GPIO28 VDDPST3 VDDA1 VDDA2 ANT_2G GND VDDA3 VDDA4 VDDA5 GND ANT_5G GND"),
        Q("esp32c6-qfn40","esp32c6","ESP32-C6",40,
            "ANT VDDA3P3 VDDA3P3 CHIP_PU VDDPST1 GPIO0 GPIO1 GPIO2 GPIO3 MTMS:4 " +
            "MTDI:5 MTCK:6 MTDO:7 GPIO8 GPIO9 GPIO10 GPIO11 GPIO12 GPIO13 SPICS0:24 " +
            "SPIQ:25 SPIWP:26 VDD_SPI:27 SPIHD:28 SPICLK:29 SPID:30 GPIO15 VDDPST2 U0TXD:16 U0RXD:17 " +
            "GPIO18 GPIO19 GPIO20 GPIO21 GPIO22 GPIO23 VDDA1 XTAL_N XTAL_P VDDA2 GND"),
        Q("esp32c6fh4-qfn32","esp32c6","ESP32-C6FH4",32,
            "ANT VDDA3P3 VDDA3P3 CHIP_PU VDDPST1 GPIO0 GPIO1 GPIO2 GPIO3 MTMS:4 MTDI:5 MTCK:6 MTDO:7 GPIO8 GPIO9 GPIO12 " +
            "GPIO13 GPIO14 GPIO15 VDDPST2 U0TXD:16 U0RXD:17 GPIO18 GPIO19 GPIO20 GPIO21 GPIO22 GPIO23 VDDA1 XTAL_N XTAL_P VDDA2 GND"),
        Q("esp32c61-qfn40","esp32c61","ESP32-C61",40,
            "ANT_2G VDDA3 VDDA4 CHIP_PU VDDPST1 XTAL_32K_P:0 XTAL_32K_N:1 GPIO2 MTMS:3 MTDI:4 " +
            "MTCK:5 MTDO:6 SDIO_CMD:25 SDIO_CLK:26 SDIO_DATA0:27 SDIO_DATA1:28 SDIO_DATA2:22 SDIO_DATA3:23 SPICS1:14 SPICS0:15 " +
            "VDDPST2 SPIQ:16 SPIWP:17 VDD_SPI:18 SPIHD:19 SPICLK:20 SPID:21 USB_D-:12 USB_D+:13 GPIO24 " +
            "GPIO8 GPIO9 U0RXD:10 U0TXD:11 GPIO29 GPIO7 VDDA1 XTAL_N XTAL_P VDDA2 GND"),
        Q("esp32h2-qfn32","esp32h2","ESP32-H2",32,
            "VDD3P3 VDD3P3 GPIO0 GPIO1 MTMS:2 MTDO:3 MTCK:4 MTDI:5 VDDPST1 GPIO8 GPIO9 GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 " +
            "CHIP_EN VBAT VDDA_PMU VDDPST2 GPIO22 U0RXD:23 U0TXD:24 GPIO25 USB_D-:26 USB_D+:27 VDD3P3 XTAL_N XTAL_P VDD3P3 VDD3P3 ANT GND"),
        Q("esp32p4-qfn104","esp32p4","ESP32-P4 rev 3.x",104,
            "GPIO1 GPIO2 GPIO3 GPIO4 GPIO5 GPIO6 GPIO7 GPIO8 VDD_LP GPIO9 GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 GPIO15 GPIO16 GPIO17 GPIO18 GPIO19 VDD_IO_0 GPIO20 GPIO21 GPIO22 GPIO23 VDD_HP_0 " +
            "FLASH_CS FLASH_Q FLASH_WP VDD_FLASH_IO FLASH_HOLD FLASH_CK FLASH_D DSI_REXT DSI_DATAP1 DSI_DATAN1 DSI_CLKN DSI_CLKP DSI_DATAP0 DSI_DATAN0 VDD_MIPI_DPHY CSI_DATAN0 CSI_DATAP0 CSI_CLKP CSI_CLKN CSI_DATAN1 CSI_DATAP1 CSI_REXT USB_DM USB_DP VDD_USBPHY GPIO24 " +
            "GPIO25 VDD_HP_1 GPIO26 GPIO27 GPIO28 GPIO29 VDD_PSRAM_0 GPIO30 GPIO31 VDD_IO_4 GPIO32 GPIO33 GPIO34 GPIO35 VDD_PSRAM_1 GPIO36 GPIO37 GPIO38 VDDO_FLASH VDDO_PSRAM VDDO_3 VDDO_4 VDD_LDO VDD_HP_2 VDD_DCDCC FB_DCDC " +
            "EN_DCDC GPIO39 GPIO40 GPIO41 GPIO42 GPIO43 VDD_IO_5 GPIO44 GPIO45 GPIO46 GPIO47 GPIO48 VDD_HP_3 GPIO49 GPIO50 GPIO51 GPIO52 VDD_IO_6 GPIO53 GPIO54 XTAL_N XTAL_P VDD_ANA VDD_BAT CHIP_PU GPIO0 GND"),
        Module("esp32-wroom32e","esp32","ESP32-WROOM-32E",[14,10,14,0],
            "GND 3V3 EN SENSOR_VP:36 SENSOR_VN:39 GPIO34 GPIO35 GPIO32 GPIO33 GPIO25 GPIO26 GPIO27 GPIO14 GPIO12 " +
            "GND GPIO13 SD2:9 SD3:10 CMD:11 CLK:6 SD0:7 SD1:8 GPIO15 GPIO2 " +
            "GPIO0 GPIO4 GPIO16 GPIO17 GPIO5 GPIO18 GPIO19 NC GPIO21 RXD0:3 TXD0:1 GPIO22 GPIO23 GND GND"),
        Module("esp32s3-wroom1","esp32s3","ESP32-S3-WROOM-1",[14,12,14,0],
            "GND 3V3 EN GPIO4 GPIO5 GPIO6 GPIO7 GPIO15 GPIO16 GPIO17 GPIO18 GPIO8 GPIO19 GPIO20 " +
            "GPIO3 GPIO46 GPIO9 GPIO10 GPIO11 GPIO12 GPIO13 GPIO14 GPIO21 GPIO47 GPIO48 GPIO45 " +
            "GPIO0 GPIO35 GPIO36 GPIO37 GPIO38 GPIO39 GPIO40 GPIO41 GPIO42 RXD0:44 TXD0:43 GPIO2 GPIO1 GND GND"),
        Module("esp32c3-wroom02","esp32c3","ESP32-C3-WROOM-02",[9,0,9,0],
            "3V3 EN GPIO4 GPIO5 GPIO6 GPIO7 GPIO8 GPIO9 GND GPIO10 RXD0:20 TXD0:21 GPIO18 GPIO19 GPIO3 GPIO2 GPIO1 GPIO0 GND"),
        Module("esp32c5-wroom1","esp32c5","ESP32-C5-WROOM-1",[14,0,14,0],
            "GND 3V3 EN GPIO2 GPIO3 GPIO0 GPIO1 GPIO6 GPIO7 GPIO8 GPIO9 GPIO10 GPIO13 GPIO14 " +
            "GPIO28 GPIO5 GPIO4 GPIO27 GPIO15 NC GPIO23 NC GPIO24 RXD0:12 TXD0:11 GPIO25 GPIO26 GND GND"),
        Module("esp32c6-wroom1","esp32c6","ESP32-C6-WROOM-1",[14,0,14,0],
            "GND 3V3 EN GPIO4 GPIO5 GPIO6 GPIO7 GPIO0 GPIO1 GPIO8 GPIO10 GPIO11 GPIO12 GPIO13 " +
            "GPIO9 GPIO18 GPIO19 GPIO20 GPIO21 GPIO22 GPIO23 NC GPIO15 RXD0:17 TXD0:16 GPIO3 GPIO2 GND GND")
    ];

    private static IReadOnlyList<DevicePackage> PackageLayouts { get; } = BuildPackageLayouts();

    private static IReadOnlyList<DevicePackage> BuildPackageLayouts()
    {
        var layouts=BuiltIn.Select(ApplyOfficialLands).Concat(HardwareDatabase.Packages
        .Where(p => !BuiltIn.Any(b => b.Name == p.Name))
        .Select(p => p with {PackageType = p.Name.Contains("DevKit") ? "Board" : p.PackageType}))
        .Concat(new[] { Preview("esp32h4","ESP32-H4",56,new(6,6,.35,.65,.18,.075,4.7)),Preview("esp32h21","ESP32-H21",36,new(4,4,.35,.55,.18,.025,2.8)) })
        .ToList();
        // Datasheet v1.8, figures 11-1/11-2: the 1U body is 6.3 mm shorter above the same pad pattern.
        const string wroomDatasheet="https://www.espressif.com/sites/default/files/documentation/esp32-s3-wroom-1_wroom-1u_datasheet_en.pdf";
        int index=layouts.FindIndex(p=>p.Id=="esp32s3-wroom1");
        var wroom=layouts[index] with {Documentation=wroomDatasheet,Source="Espressif ESP32-S3-WROOM-1/1U datasheet v1.8, Fig. 11-1 and ordering tables"};
        layouts[index]=wroom;
        PadGeometry Shift(PadGeometry pad)=>pad with {Ymm=pad.Ymm-6.3};
        layouts.Add(wroom with
        {
            Id="esp32s3-wroom1u",Name="ESP32-S3-WROOM-1U",
            ImportedGeometry=wroom.Geometry with {HeightMm=19.2,AntennaMm=0,FirstSidePinMm=1.19},
            Pins=wroom.Pins.Select(pin=>pin with
            {
                Land=Shift(wroom.GetPadGeometry(pin)),
                Lands=pin.Lands?.Select(Shift).ToArray()
            }).ToArray(),
            Source="Espressif ESP32-S3-WROOM-1/1U datasheet v1.8, Fig. 11-2"
        });
        int wroom2Index=layouts.FindIndex(p=>p.Name=="ESP32-S3-WROOM-2");
        if(wroom2Index>=0)layouts[wroom2Index]=layouts[wroom2Index] with
        {
            OctalMemoryRequired=true,OctalFlashRequired=true,
            Documentation="https://www.espressif.com/sites/default/files/documentation/esp32-s3-wroom-2_datasheet_en.pdf",Source="Espressif ESP32-S3-WROOM-2 datasheet, pinout and ordering tables"
        };
        return layouts;
    }

    private static DevicePackage ApplyOfficialLands(DevicePackage package)
    {
        string sourceName=package.Name=="ESP32-WROOM-32E"?"ESP32-WROOM-E":package.Name;
        var imported=HardwareDatabase.Packages.FirstOrDefault(p=>p.Name==sourceName);
        if(imported is null||imported.Pins.Count!=package.Pins.Count||Math.Abs(imported.Geometry.WidthMm-package.Geometry.WidthMm)>.1||Math.Abs(imported.Geometry.HeightMm-package.Geometry.HeightMm)>.1)return package;
        return package with {Pins=package.Pins.Select(pin=>
        {
            var actual=imported.Pins.FirstOrDefault(p=>p.Number==pin.Number);
            return actual is null?pin:pin with {Land=actual.Land,Lands=actual.Lands,Side=actual.Side,Order=actual.Order};
        }).ToArray(),Source=imported.Source};
    }

    public static IReadOnlyList<DevicePackage> All { get; } = PackageLayouts.Concat(Variants()).ToArray();

    private static IEnumerable<DevicePackage> Variants()
    {
        foreach(var variant in HardwareDatabase.Variants)
        {
            var package=PackageLayouts.Single(p=>p.Id==variant.Template);
            yield return package with {Id="part-"+variant.Name.ToLowerInvariant(),Name=variant.Name,ImportedGeometry=package.Geometry,
                IntegratedFlashMb=variant.IntegratedFlashMb,IntegratedPsramMb=variant.IntegratedPsramMb,
                OctalMemoryRequired=variant.OctalMemoryRequired,OctalFlashRequired=variant.OctalFlashRequired,
                Documentation=package.IsModule?package.Documentation:"https://www.espressif.com/en/products/socs/"};
        }
    }

    // Official Espressif PADS ASC land patterns establish dimensions and pad numbering. Pin functions are pending a public datasheet.
    private static DevicePackage Preview(string target,string model,int count,PackageGeometry geometry)
    {
        var pins=Enumerable.Range(1,count).Select(n=>new PhysicalPin(n,"待核实",null,"Unknown",(n-1)/(count/4),(n-1)%(count/4))).ToList();
        pins.Add(new(count+1,"EP",null,"Unknown",4,0));
        return new(target+"-pending",target,model,$"QFN{count}",[count/4,count/4,count/4,count/4],pins,geometry,
            $"https://www.espressif.com/sites/default/files/chips-dxf/{model}_Footprint_0.asc","Espressif PADS ASC");
    }

    public static IReadOnlyList<DevicePackage> ForTarget(string target) => All.Where(p => p.Target == target).ToArray();
    public static DevicePackage ForProject(ProjectConfig project) => ForTarget(project.Target).FirstOrDefault(p=>p.Id==project.PackageId)
        ?? ForTarget(project.Target).First();
    public static bool IsExposed(ProjectConfig project,int gpio) => ForProject(project).Pins.Any(p=>p.Gpio==gpio&&p.IsExposedGpio);

    // Geometry from the corresponding named KiCad footprints and Espressif package drawings.
    // Land sizes are recommended PCB land pattern dimensions, not a manufacturing tolerance drawing.
    internal static PackageGeometry Geometry(string id)=>id switch
    {
        "esp32-qfn48"=>new(5,5,.35,.65,.2,.075,3.7),
        "esp32-qfn48-6mm"=>new(6,6,.4,.8,.2,.05,4.3),
        "esp32s2-qfn56" or "esp32s3-qfn56"=>new(7,7,.4,.875,.2,.0625,5.6),
        "esp32c2-qfn24"=>new(4,4,.5,.775,.25,.0125,2.8),
        "esp32c3-qfn32"=>new(5,5,.5,.875,.25,.0625,3.45),
        "esp32c5-qfn48"=>new(6,6,.4,.8,.2,.05,4.6),
        "esp32c6-qfn40"=>new(5,5,.4,.825,.25,.0625,3.6),
        "esp32c6fh4-qfn32"=>new(5,5,.5,.8,.25,.05,3.6),
        "esp32c61-qfn40"=>new(5,5,.4,.65,.2,.075,3.3),
        "esp32h2-qfn32"=>new(4,4,.4,.7,.2,0,2.9),
        "esp32p4-qfn104"=>new(10,10,.35,.65,.2,.125,7.5),
        "esp32-wroom32e"=>new(18,25.5,1.27,1.5,.9,.25,0,5.94,7.49),
        "esp32s3-wroom1"=>new(18,25.5,1.27,1.5,.9,.25,0,5.94,7.49),
        "esp32c3-wroom02"=>new(18,20,1.5,1.5,.9,.25,0,6,7.1),
        "esp32c5-wroom1"=>new(18,27.5,1.27,1.5,.9,.25,0,6.5,7.99),
        "esp32c6-wroom1"=>new(18,25.5,1.27,1.5,.9,.25,0,6,7.49),
        _=>throw new ArgumentException($"未知封装 {id}。")
    };

    private static DevicePackage Q(string id,string target,string name,int count,string pads) => Make(id,target,name,$"QFN{count}",[count/4,count/4,count/4,count/4],pads);
    private static DevicePackage Module(string id,string target,string name,int[] sides,string pads) => Make(id,target,name,"Module",sides,pads);

    private static DevicePackage Make(string id,string target,string name,string type,int[] sides,string pads)
    {
        var names=pads.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(names.Length!=sides.Sum()+1)throw new InvalidDataException($"{name}: 封装引脚数量不正确。");
        var list=new List<PhysicalPin>();
        int number=1;
        for(int side=0;side<4;side++)
            for(int order=0;order<sides[side];order++)
            {
                list.Add(Pin(number,names[number-1],side,order));
                number++;
            }
        list.Add(Pin(number,names[number-1],4,0));
        return new(id,target,name,type,sides,list);
    }

    private static PhysicalPin Pin(int number,string token,int side,int order)
    {
        var parts=token.Split(':',2);
        string name=parts[0];
        int? gpio=parts.Length==2?int.Parse(parts[1]):Regex.IsMatch(name,@"^GPIO\d+$")?int.Parse(name[4..]):null;
        string category=name.StartsWith("VDD")||name is "GND" or "3V3" or "VBAT"?"Power":
            name=="NC"?"NC":gpio.HasValue?"GPIO":name.StartsWith("ANT")||name.StartsWith("LNA")?"RF":
            name.StartsWith("CHIP")||name=="EN"?"Enable":"Dedicated";
        return new(number,name,gpio,category,side,order);
    }
}
