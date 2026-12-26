using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
namespace ESP32CubeMX.Core;

/// <summary>Offline HAL2 generation from verified pin transactions, not a board example.</summary>
public static class Stm32Hal2ProjectGenerator
{
    private sealed record Target(string Ref,string Order,string Family,string Device,string Define,string Linker,string Flags);
    private static readonly Target[] Targets=[
        new("STM32C531CBTx","STM32C531CBT6","stm32c5xx","stm32c531xx","STM32C531xx","stm32c531xb_flash","-mcpu=cortex-m33 -mthumb -mfpu=fpv5-sp-d16 -mfloat-abi=hard"),
        new("STM32G553CBTx","STM32G553CBT6","stm32g5xx","stm32g553xx","STM32G553xx","stm32g553xb_flash","-mcpu=cortex-m33 -mthumb -mfpu=fpv5-sp-d16 -mfloat-abi=hard"),
        new("STM32H7P4VGTx","STM32H7P4VGT6","stm32h7pxx","stm32h7p4xx","STM32H7P4xx","stm32h7p4xg_flash","-mcpu=cortex-m7 -mthumb -mfpu=fpv5-d16 -mfloat-abi=hard")];
    public static bool IsSupported(string ppn,string orderCode,string context)=>
        Stm32Hal2GpioTargets.Template(ppn,orderCode,context)!=null;
    public static void Generate(Stm32Hal2PinConfiguration configuration,string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if(!IsSupported(configuration.Entry.ReferenceName,configuration.OrderCode,configuration.Context))
            throw new NotSupportedException("该订购型号或安全上下文未验证，不能生成 STM32 工程。");
        if(!Stm32Hal2GpioTargets.Matches(configuration.Entry,configuration.OrderCode,configuration.Context)) throw new InvalidDataException("芯片包与已验证配置不匹配。");
        var template=Stm32Hal2GpioTargets.Template(configuration.Entry.ReferenceName,configuration.OrderCode,configuration.Context);
        var t=Targets.Single(x=>x.Order==template) with { Order=configuration.OrderCode };
        if(configuration.Routes.Count==0) throw new InvalidDataException("请先分配普通 GPIO 并设置输入或输出。");
        var setup=new StringBuilder();var ports=new SortedSet<char>();var used=new HashSet<string>();
        foreach(var route in configuration.Routes)
        {
            if(route.Signal!="GPIO" || route.Alternate!=null)
                throw new NotSupportedException("当前配置含尚不支持的外设或复用信号："+route.Signal+"。未生成任何文件。");
            var m=Regex.Match(route.DiePad,@"\AP([A-I])(1[0-5]|[0-9])\z",RegexOptions.CultureInvariant);
            if(!m.Success || !used.Add(route.DiePad) || !configuration.Candidates(route.Position).Contains(route) || !configuration.SupportsGpioSettings(route.Position))
                throw new InvalidDataException("无法验证 GPIO 在此型号及封装中的分配："+route.DiePad);
            var settings=configuration.GetGpio(route.Position)??throw new InvalidDataException("未指定 GPIO 电气属性："+route.DiePad);
            bool output=settings.Mode switch{"Input"=>false,"OutputPushPull"=>true,_=>throw new NotSupportedException("不支持的 GPIO 模式。")};
            if(output!=settings.InitialHigh.HasValue)throw new InvalidDataException("输出须指定初始电平，输入不可指定。");
            string pull=settings.Pull switch{"None"=>"NO","Up"=>"UP","Down"=>"DOWN",_=>throw new NotSupportedException("不支持的上下拉设置。")};
            char port=m.Groups[1].Value[0];if(port=='I' && t.Family!="stm32h7pxx")throw new InvalidDataException("不支持的端口。");
            ports.Add(port);setup.AppendLine("  { /* "+route.DiePad+" */");
            setup.AppendLine("    hal_gpio_config_t cfg = {0};");
            setup.AppendLine("    cfg.mode = HAL_GPIO_MODE_"+(output?"OUTPUT":"INPUT")+";");
            setup.AppendLine("    cfg.pull = HAL_GPIO_PULL_"+pull+";");
            if(output){setup.AppendLine("    cfg.output_type = HAL_GPIO_OUTPUT_PUSHPULL;\n    cfg.speed = HAL_GPIO_SPEED_FREQ_LOW;");
                setup.AppendLine("    cfg.init_state = HAL_GPIO_PIN_"+(settings.InitialHigh==true?"SET":"RESET")+";");}
            setup.AppendLine($"    if (HAL_GPIO_Init(HAL_GPIO{port}, HAL_GPIO_PIN_{m.Groups[2].Value}, &cfg) != HAL_OK) Error_Handler();\n  }}");
        }
        string dest=Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parent=Path.GetDirectoryName(dest)??throw new IOException("不能输出到卷根目录。");
        if(!Directory.Exists(parent)||File.Exists(dest)||Directory.Exists(dest))throw new IOException("请选择现有父目录中的新工程目录；不会覆盖已有文件或目录。");
        using var stream=typeof(Stm32Hal2ProjectGenerator).Assembly.GetManifestResourceStream("SECubemx.Hal2Sdk."+t.Ref+".zip")??throw new IOException("安装缺少此芯片的离线源码资源。");
        string stage=Path.Combine(parent,".secubemx-hal2-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        try
        {
            ZipFile.ExtractToDirectory(stream,stage,overwriteFiles:false);
            var src=Path.Combine(stage,"Core","Src");Directory.CreateDirectory(src);
            string main="#include \"stm32_hal.h\"\n\nstatic void Error_Handler(void) { __disable_irq(); for (;;) {} }\n"+
                "void SysTick_Handler(void) { HAL_IncTick(); }\n\nint main(void)\n{\n  if (HAL_Init() != HAL_OK) Error_Handler();\n"+
                string.Concat(ports.Select(p=>$"  HAL_RCC_GPIO{p}_EnableClock();\n"))+setup+"  for (;;) {}\n}\n";
            File.WriteAllText(Path.Combine(src,"main.c"),main);
            string cmake="""
                cmake_minimum_required(VERSION 3.20)
                set(CMAKE_SYSTEM_NAME Generic)
                set(CMAKE_TRY_COMPILE_TARGET_TYPE STATIC_LIBRARY)
                if(NOT DEFINED CMAKE_C_COMPILER)
                  set(CMAKE_C_COMPILER arm-none-eabi-gcc)
                endif()
                project(@ORDER@ LANGUAGES C)
                if(NOT CMAKE_C_COMPILER_ID STREQUAL "GNU")
                  message(FATAL_ERROR "This HAL2 target requires Arm GNU Embedded GCC.")
                endif()
                set(MCU_FLAGS @FLAGS@)
                add_executable(@ORDER@.elf Core/Src/main.c
                  Vendor/DFP/Source/startup_@DEVICE@.c
                  Vendor/DFP/Source/Templates/system_@FAMILY@.c
                  Vendor/HAL2/hal/@FAMILY@_hal.c
                  Vendor/HAL2/hal/@FAMILY@_hal_cortex.c
                  Vendor/HAL2/hal/@FAMILY@_hal_flash.c
                  Vendor/HAL2/hal/@FAMILY@_hal_gpio.c
                  Vendor/HAL2/hal/@FAMILY@_hal_pwr.c
                  Vendor/HAL2/hal/@FAMILY@_hal_rcc.c
                  Vendor/HAL2/os_port/no_os/stm32_hal_os.c)
                target_include_directories(@ORDER@.elf PRIVATE Core/Inc Vendor/DFP/Include
                  Vendor/HAL2/hal Vendor/HAL2/ll Vendor/HAL2/os_port/no_os Vendor/CMSIS/CMSIS/Core/Include)
                target_compile_definitions(@ORDER@.elf PRIVATE @DEFINE@)
                target_compile_options(@ORDER@.elf PRIVATE ${MCU_FLAGS} -Os -ffunction-sections -fdata-sections)
                target_link_options(@ORDER@.elf PRIVATE ${MCU_FLAGS} -Wl,--gc-sections "-T${CMAKE_CURRENT_SOURCE_DIR}/Vendor/DFP/Source/Templates/gcc/linker/@LINKER@.ld" --specs=nano.specs --specs=nosys.specs)
                find_program(OBJCOPY arm-none-eabi-objcopy REQUIRED)
                add_custom_command(TARGET @ORDER@.elf POST_BUILD COMMAND "${OBJCOPY}" -O binary "$<TARGET_FILE:@ORDER@.elf>" "${CMAKE_CURRENT_BINARY_DIR}/@ORDER@.bin" VERBATIM)
                """;
            cmake=cmake.Replace("@ORDER@",t.Order).Replace("@FLAGS@",t.Flags).Replace("@DEVICE@",t.Device)
                .Replace("@FAMILY@",t.Family).Replace("@DEFINE@",t.Define).Replace("@LINKER@",t.Linker);
            File.WriteAllText(Path.Combine(stage,"CMakeLists.txt"),cmake+"\n");
            configuration.Save(Path.Combine(stage,t.Order+".stmx"));
            File.WriteAllText(Path.Combine(stage,"README.md"),$"""
                # {t.Order} · SECubemx STM32 工程
                由当前 GPIO 设置生成，不是板卡示例。固件不改变安全域（NoTZ），使用官方 SystemInit 的默认时钟。
                源码 Core/Src/main.c 包含每个引脚的上下拉，以及输出引脚的初始电平。未生成复用外设、DMA、中断或自定义时钟。
                随工程提供所需官方 HAL2、DFP 与 CMSIS 源码，不需另外安装芯片包、CubeMX 或 Java。
                安装 Arm GNU Embedded GCC（验证版本 14.3.1）、CMake 3.20+ 与 Ninja 并加入 PATH 后：
                    cmake -S . -B build -G Ninja
                    cmake --build build
                输出 build/{t.Order}.elf 和 build/{t.Order}.bin，不会自动烧录。上板前请核对硬件接线及初始电平。
                各组件许可证在 Vendor 各子目录中，完整来源清单见 Vendor/source-manifest.json。
                """);
            Directory.Move(stage,dest);
        }
        finally { if(Directory.Exists(stage))Directory.Delete(stage,true); }
    }
}
