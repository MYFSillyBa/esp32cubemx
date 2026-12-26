namespace ESP32CubeMX.Core;

public sealed record Stm32PeripheralUse(string Instance,string Kind,IReadOnlyList<Stm32PinAssignment> Pins,PeripheralConfig Settings)
{
    public bool Has(string role)=>Pins.Any(p=>p.Function.EndsWith("_"+role,StringComparison.Ordinal));
    public Stm32PinAssignment? Pin(string role)=>Pins.FirstOrDefault(p=>p.Function.EndsWith("_"+role,StringComparison.Ordinal));
}

public static class Stm32ProjectRules
{
    public static Stm32ProjectConfig NewProject(string name="MySTM32Project")
    {
        var project=new Stm32ProjectConfig{Name=name,CubeF4Path=FindCubeF4Path()??""};
        project.Clock=Stm32Clock.Preset("HSE",8,168);
        return project;
    }

    public static string? FindCubeF4Path()
    {
        var candidates=new List<string>();
        foreach(string variable in new[]{"STM32_CUBE_F4_PATH","STM32CUBEF4_PATH","STM32CUBE_F4_REPOSITORY"})
        {
            string? value=Environment.GetEnvironmentVariable(variable);
            if(!string.IsNullOrWhiteSpace(value))
            {
                if(variable=="STM32CUBE_F4_REPOSITORY")candidates.AddRange(Directory.Exists(value)?Directory.GetDirectories(value,"STM32Cube_FW_F4_*"):[]);
                else candidates.Add(value);
            }
        }
        var explicitSdk=candidates.FirstOrDefault(IsCubeF4Path);
        if(explicitSdk is not null)return explicitSdk;
        var managed=Stm32SupportPackageManager.GetManagedRoots("Firmware","STM32F4").FirstOrDefault(IsCubeF4Path);
        if(managed is not null)return managed;
        var external=Stm32SupportPackageManager.GetExternalRoots("Firmware","STM32F4").FirstOrDefault(IsCubeF4Path);
        if(external is not null)return external;
        foreach(string root in new[]{@"C:\STM32Cube_FW",@"D:\STM32Cube_FW",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"STM32Cube","Repository")})
            if(Directory.Exists(root))candidates.AddRange(Directory.GetDirectories(root,"STM32Cube_FW_F4_*"));
        return candidates.Where(IsCubeF4Path).OrderByDescending(p=>p,StringComparer.OrdinalIgnoreCase).FirstOrDefault()??"";
    }

    public static bool IsCubeF4Path(string path)=>!string.IsNullOrWhiteSpace(path)
        &&File.Exists(Path.Combine(path,"Drivers","CMSIS","Device","ST","STM32F4xx","Include","stm32f4xx.h"))
        &&File.Exists(Path.Combine(path,"Drivers","STM32F4xx_HAL_Driver","Inc","stm32f4xx_hal.h"))
        &&File.Exists(Path.Combine(path,"Drivers","STM32F4xx_HAL_Driver","Inc","stm32f4xx_hal_conf_template.h"));

    public static string KindOfInstance(string instance)
        =>instance.StartsWith("USART",StringComparison.Ordinal)||instance.StartsWith("UART",StringComparison.Ordinal)?"UART":
          instance.StartsWith("I2C",StringComparison.Ordinal)?"I2C":
          instance.StartsWith("SPI",StringComparison.Ordinal)?"SPI":
          instance.StartsWith("TIM",StringComparison.Ordinal)?"TIM":
          instance.StartsWith("ADC",StringComparison.Ordinal)?"ADC":"";
    public static bool IsPeripheralFunction(string function)=>!string.IsNullOrEmpty(function)&&!function.StartsWith("GPIO_",StringComparison.Ordinal)&&function.Contains('_');
    public static (string Instance,string Role) Split(string function)
    {
        int index=function.IndexOf('_');return index<0?("",function):(function[..index],function[(index+1)..]);
    }

    public static PeripheralConfig DefaultSettings(string kind,string instance)
    {
        var config=new PeripheralConfig{Kind=kind,Instance=instance};
        switch(kind)
        {
            case "UART":config.Parameters["BaudRate"]="115200";config.Parameters["WordLength"]="8";config.Parameters["StopBits"]="1";config.Parameters["Parity"]="0";config.Parameters["Mode"]="0";break;
            case "I2C":config.Parameters["ClockHz"]="100000";break;
            case "SPI":config.Parameters["ClockHz"]="1000000";config.Parameters["Mode"]="0";break;
            case "TIM":config.Parameters["FrequencyHz"]="1000";config.Parameters["DutyPercent"]="50";break;
        }
        return config;
    }

    /// <summary>Make the serialized settings list match the functions currently assigned to pins.</summary>
    public static void SynchronizePeripherals(Stm32ProjectConfig project)
    {
        var active=PinsByInstance(project);
        foreach(var (instance,kind) in active)
        {
            var settings=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
            if(settings is null)project.Peripherals.Add(DefaultSettings(kind,instance));
            else settings.Kind=kind;
        }
        project.Peripherals.RemoveAll(p=>!active.ContainsKey(p.Instance));
    }

    private static Dictionary<string,string> PinsByInstance(Stm32ProjectConfig project)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var assignment in project.Pins.Where(p=>IsPeripheralFunction(p.Function)))
        {
            var (instance,_)=Split(assignment.Function);string kind=KindOfInstance(instance);
            if(kind.Length>0)result[instance]=kind;
        }
        return result;
    }

    public static IReadOnlyList<Stm32PeripheralUse> EffectivePeripherals(Stm32ProjectConfig project)
    {
        var result=new List<Stm32PeripheralUse>();
        foreach(var group in project.Pins.Where(p=>IsPeripheralFunction(p.Function)).GroupBy(p=>Split(p.Function).Instance))
        {
            string kind=KindOfInstance(group.Key);if(kind.Length==0)continue;
            var settings=project.Peripherals.FirstOrDefault(p=>p.Instance==group.Key)
                ??DefaultSettings(kind,group.Key);
            result.Add(new(group.Key,kind,group.ToArray(),settings));
        }
        return result;
    }

    public static int Read(PeripheralConfig settings,string key,int fallback)=>int.TryParse(settings.Parameters.GetValueOrDefault(key),out int value)?value:fallback;

    public static IReadOnlyList<Diagnostic> Validate(Stm32ProjectConfig project)
    {
        var errors=new List<Diagnostic>();
        void Error(string message,string category="配置")=>errors.Add(new("错误",message,category));
        void Warn(string message,string category="配置")=>errors.Add(new("警告",message,category));
        void Range(Stm32PeripheralUse use,string key,int fallback,int min,int max,string label)
        {
            int value=fallback;
            if(use.Settings.Parameters.TryGetValue(key,out string? text)&&!int.TryParse(text,out value))
            {Error($"{use.Instance} {label} 必须是整数。","外设");return;}
            if(value<min||value>max)Error($"{use.Instance} {label} 必须在 {min}–{max} 之间。","外设");
        }
        if(string.IsNullOrWhiteSpace(project.Name))Error("工程名称不能为空。");
        else if(!System.Text.RegularExpressions.Regex.IsMatch(project.Name,"^[A-Za-z_][A-Za-z0-9_]*$"))Error("工程名称需以字母或下划线开头，且只能包含字母、数字和下划线。","工程");
        Stm32Mcu? mcu=null;
        if(!Stm32Catalog.Mcus.TryGetValue(project.Target??"",out mcu))Error("未知的 STM32 芯片目标。","芯片");
        if(!Stm32ProjectRules.IsCubeF4Path(project.CubeF4Path))Error("请先在“工程管理”中设置正确的 STM32CubeF4 固件包路径。","工程");
        if(!project.GenerateCMake&&!project.GenerateKeil)Error("至少选择一种工程输出：CMake 或 Keil MDK-ARM。","工程");
        var clock=Stm32Clock.Calculate(project.Clock);
        foreach(string message in clock.Errors)Error(message,"时钟");
        if(mcu is null)return errors;
        var seenPins=new HashSet<string>(StringComparer.Ordinal);var seenFunctions=new HashSet<string>(StringComparer.Ordinal);var extiBits=new Dictionary<int,string>();
        foreach(var assignment in project.Pins)
        {
            if(string.IsNullOrEmpty(assignment.Function))continue;
            var pin=mcu.FindPin(assignment.Pin);
            if(pin is null){Error($"芯片 {mcu.Name} 没有引脚 {assignment.Pin}。","引脚");continue;}
            if(!pin.IsIo){Error($"{pin.Name} 是{TypeLabel(pin.Type)}引脚，不能分配 GPIO 或复用功能。","引脚");continue;}
            if(!seenPins.Add(pin.Name))Error($"{pin.Name} 被重复分配。","引脚");
            if(!Stm32Catalog.IsAllowed(mcu,pin,assignment.Function))Error($"{pin.Name} 不支持功能 {assignment.Function}。","引脚");
            if(!assignment.Function.StartsWith("GPIO_",StringComparison.Ordinal)&&!seenFunctions.Add(assignment.Function))Error($"功能 {assignment.Function} 被多个引脚重复分配。","引脚");
            if(assignment.PullUp&&assignment.PullDown)Error($"{pin.Name} 不能同时启用上拉和下拉。","引脚");
            if(assignment.Function=="GPIO_Interrupt")
            {
                if(extiBits.TryGetValue(pin.Bit,out string? other))Error($"{pin.Name} 与 {other} 共用 EXTI{pin.Bit} 线路，不能同时作为外部中断。","引脚");
                else extiBits[pin.Bit]=pin.Name;
                if(assignment.InterruptMode is not ("Both" or "Rising" or "Falling"))Error($"{pin.Name} 的中断模式无效。","引脚");
            }
            if(assignment.Function.StartsWith("ADC1_",StringComparison.Ordinal)&&(assignment.PullUp||assignment.PullDown))Warn($"{pin.Name} 为模拟输入，上下拉配置不会启用。","引脚");
        }
        foreach(var use in EffectivePeripherals(project))
        {
            if(use.Kind is "UART" or "I2C" or "SPI" or "TIM" or "ADC")
            {
                if(use.Pins.Any(p=>p.Locked))Warn($"{use.Instance} 含锁定引脚；重新生成代码前请确认接线。","外设");
            }
            switch(use.Kind)
            {
                case "UART":
                    if(!use.Has("TX")&&!use.Has("RX"))Error($"{use.Instance} 至少需要 TX 或 RX 一个引脚。","外设");
                    if(!use.Has("TX")||!use.Has("RX"))Warn($"{use.Instance} 只配置了单向引脚，将按当前可用信号生成。","外设");
                    Range(use,"BaudRate",115200,1200,10_000_000,"波特率");
                    int word=Read(use.Settings,"WordLength",8);if(word is not (8 or 9))Error($"{use.Instance} WordLength 只支持 8 或 9。","外设");
                    Range(use,"StopBits",1,1,2,"停止位");Range(use,"Parity",0,0,2,"校验位");Range(use,"Mode",0,0,2,"方向");break;
                case "I2C":
                    if(!use.Has("SCL")||!use.Has("SDA"))Error($"{use.Instance} 需要同时配置 SCL 和 SDA 引脚。","外设");
                    Range(use,"ClockHz",100000,1000,400000,"I²C 时钟");break;
                case "SPI":
                    if(!use.Has("SCK"))Error($"{use.Instance} 需要配置 SCK。","外设");
                    if(!use.Has("MOSI")&&!use.Has("MISO"))Error($"{use.Instance} 至少需要 MOSI 或 MISO。","外设");
                    Range(use,"ClockHz",1000000,1000,84_000_000,"SPI 时钟");Range(use,"Mode",0,0,3,"SPI 模式");break;
                case "TIM":
                    Range(use,"FrequencyHz",1000,1,1_000_000,"PWM 频率");Range(use,"DutyPercent",50,1,99,"占空比");
                    if(clock.Valid)
                    {
                        double timerHz=clock.TimerHzFor(use.Instance),total=timerHz/Math.Max(1,Read(use.Settings,"FrequencyHz",1000));
                        if(total<2||total>65536.0*65536)Error($"{use.Instance} 的 PWM 频率无法用 16 位定时器生成。","外设");
                    }
                    if(use.Pins.Any(p=>!p.Function.Contains("_CH",StringComparison.Ordinal)))Error($"{use.Instance} 只能使用通道输出引脚。","外设");break;
                case "ADC":
                    if(use.Instance!="ADC1")Error($"{use.Instance} 当前只开放 ADC1。","外设");
                    if(use.Pins.Count>1)Error($"{use.Instance} 当前版本每个 ADC 实例只支持一个输入通道；请只保留一个 ADC1_INx。","外设");break;
            }
            if(use.Kind=="SPI")
            {
                // F4 SPI on APB2 (SPI1) / APB1 (SPI2-3) can prescale down to HCLK/256; at least one valid prescaler must exist.
                double bus=use.Instance=="SPI1"?clock.Apb2Hz:clock.Apb1Hz;
                if(clock.Valid&&bus>0&&Read(use.Settings,"ClockHz",1000000)<bus/256)Warn($"{use.Instance} 请求的 SPI 时钟低于可选最低速率，将使用最大预分频。","外设");
            }
        }
        return errors;
    }

    private static string TypeLabel(string type)=>type switch{"Power"=>"电源","Reset"=>"复位","Boot"=>"启动","I/O"=>"I/O",_=>type};
}
