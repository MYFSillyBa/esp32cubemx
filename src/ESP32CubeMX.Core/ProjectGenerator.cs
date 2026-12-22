using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ESP32CubeMX.Core;

public static class ProjectGenerator
{
    public static void Generate(ProjectConfig project, string directory)
    {
        var errors = ConfigValidator.Validate(project).Where(d => d.Severity == "错误").ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join("\n", errors.Select(d => d.Message)));
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        string manifestPath = Path.Combine(directory, ".esp32mx-generated.json");
        string projectPath = Path.Combine(directory, "project.espmx");
        if (File.Exists(projectPath))
        {
            if (!File.Exists(manifestPath)) throw new IOException("目录中存在其他工程的 project.espmx，请选择新的输出目录。");
            if (ProjectStore.Load(projectPath).Target != project.Target) throw new IOException("目标芯片已更换，请选择新的输出目录，避免旧目标构建缓存冲突。");
        }
        var previous = File.Exists(manifestPath)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifestPath)) ?? []
            : new Dictionary<string, string>();
        var files = Render(project);
        string defaultsPath=Path.Combine(directory,"sdkconfig.defaults");
        bool defaultsChanged=previous.TryGetValue("sdkconfig.defaults",out string? oldDefaults)&&oldDefaults!=Hash(files["sdkconfig.defaults"])&&
            (!File.Exists(defaultsPath)||DefaultsValues(File.ReadAllText(defaultsPath))!=DefaultsValues(files["sdkconfig.defaults"]));
        var writes=new Dictionary<string,string>();
        var deletes=new List<string>();
        var next=new Dictionary<string,string>();
        foreach (var (relative, contents) in files)
        {
            string path=OutputPath(directory,relative);
            string? old=File.Exists(path)?File.ReadAllText(path):null;
            string generated=contents;
            var template=new UserCodeMerger(contents);
            previous.TryGetValue(relative,out string? known);
            if(old is not null&&old!=contents)
            {
                var existing=new UserCodeMerger(old);
                bool owned=known is not null&&Matches(old,existing,known);
                bool sameSkeleton=File.Exists(manifestPath)&&template.HasBlocks&&existing.HasBlocks&&template.Skeleton==existing.Skeleton;
                if(template.HasBlocks&&(owned||sameSkeleton))generated=template.Merge(existing);
                else if(owned||File.Exists(manifestPath)&&IsLegacyTemplate(relative,old))generated=contents;
                else if(IsEditableFile(relative))
                {
                    if(known is not null)next[relative]=known;
                    continue;
                }
                else throw new IOException($"文件已存在或生成区被手动修改，已保留：{relative}");
            }
            if(!IsEditableFile(relative)||template.HasBlocks)next[relative]=template.HasBlocks?"user-v1:"+Hash(template.Skeleton):Hash(contents);
            if(old!=generated)writes[path]=generated;
        }
        foreach (var (relative, known) in previous.Where(pair => !files.ContainsKey(pair.Key) && !IsEditableFile(pair.Key)))
        {
            string path=OutputPath(directory,relative);
            if(!File.Exists(path))continue;
            string old=File.ReadAllText(path);
            var sections=new UserCodeMerger(old);
            if(Matches(old,sections,known)&&!sections.HasContent)deletes.Add(path);
            else next[relative]=known;
        }
        // ESP-IDF defaults are re-evaluated by the next build using an app-owned config.
        // Delete only when our managed defaults changed, keeping external sdkconfig files untouched.
        string configFile = Path.Combine(directory, ".esp32mx", "sdkconfig");
        if(defaultsChanged&&File.Exists(configFile))deletes.Add(configFile);
        writes[manifestPath]=JsonSerializer.Serialize(next,ProjectStore.Json);
        writes[projectPath]=JsonSerializer.Serialize(project,ProjectStore.Json);
        var originals=writes.Keys.Concat(deletes).Distinct().ToDictionary(p=>p,p=>File.Exists(p)?File.ReadAllBytes(p):null);
        var changed=new List<string>();
        try
        {
            foreach(var (path,content) in writes){ProjectStore.WriteAtomically(path,content);changed.Add(path);}
            foreach(string path in deletes){File.Delete(path);changed.Add(path);}
        }
        catch
        {
            foreach(string path in changed.AsEnumerable().Reverse())
                if(originals[path] is byte[] bytes)File.WriteAllBytes(path,bytes);else File.Delete(path);
            throw;
        }
    }

    private static bool Matches(string contents,UserCodeMerger sections,string known)=>known.StartsWith("user-v1:",StringComparison.Ordinal)?known=="user-v1:"+Hash(sections.Skeleton):known==Hash(contents);

    private static string OutputPath(string root,string relative)
    {
        string path=Path.GetFullPath(Path.Combine(root,relative));
        string prefix=Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar;
        if(Path.IsPathRooted(relative)||!path.StartsWith(prefix,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))throw new IOException("生成清单含有无效路径。");
        for(string? parent=path;parent is not null&&!string.Equals(parent,root,StringComparison.OrdinalIgnoreCase);parent=Path.GetDirectoryName(parent))
            if((File.Exists(parent)||Directory.Exists(parent))&&File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))throw new IOException($"生成路径含有文件链接：{relative}");
        return path;
    }

    private static string Hash(string contents) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)));
    private static string DefaultsValues(string contents)=>string.Join('\n',contents.Split('\n').Select(line=>line.Trim()).Where(line=>line.Length>0&&!line.StartsWith('#')));

    public static bool IsEditableFile(string path) => path is "main/main.c" or "main/CMakeLists.txt" or "components/esp32mx_config/ulp/user.c";

    private static bool IsLegacyTemplate(string path,string text)
    {
        string? legacy=path switch
        {
            "main/main.c"=>"#include \"esp32mx.h\"\n\nvoid app_main(void)\n{\n    esp32mx_init();\n    // Add application logic here. This file is preserved on regeneration.\n}\n",
            "main/CMakeLists.txt"=>"idf_component_register(SRCS \"main.c\" INCLUDE_DIRS \".\" REQUIRES esp32mx_config)\n",
            "components/esp32mx_config/ulp/user.c"=>"/* User low-power application code. Preserved on regeneration. */\nvoid esp32mx_ulp_step(void)\n{\n    // Add low-power application logic here.\n}\n",
            _=>null
        };
        return legacy is not null && text.Replace("\r\n","\n")==legacy;
    }

    private static string FileHeader(string path,string purpose)
    {
        string protection=IsEditableFile(path)?"User changes are preserved on regeneration. / 重新生成时保留用户修改。":"Generated configuration; update it in ESP32CubeMX. / 自动生成的配置，请通过 ESP32CubeMX 更新。";
        string[] lines=["Generated by ESP32CubeMX / 由 ESP32CubeMX 生成",$"File / 文件: {Path.GetFileName(path)}",purpose,protection];
        if(Path.GetExtension(path) is ".c" or ".h" or ".S")return "/*\n"+string.Join('\n',lines.Select(line=>" * "+line))+"\n */\n\n";
        string prefix=Path.GetExtension(path)==".ini"?"; ":"# ";
        return string.Join('\n',lines.Select(line=>prefix+line))+"\n\n";
    }

    private const string MainSource="""
        #include "esp32mx.h"

        /* USER CODE BEGIN Includes / 用户头文件 */
        /* USER CODE END Includes */

        /* USER CODE BEGIN Declarations / 用户变量和函数 */
        /* USER CODE END Declarations */

        // ESP-IDF application entry point / ESP-IDF 应用程序入口
        void app_main(void)
        {
            /* USER CODE BEGIN BeforeInit / 初始化前的用户代码 */
            /* USER CODE END BeforeInit */

            // Initialize configured GPIO, peripherals and system services.
            // 初始化 GPIO、外设以及已配置的系统服务。
            esp32mx_init();

            /* USER CODE BEGIN Application / 应用业务代码 */
            // Add your application logic here. / 在此编写业务逻辑。
            /* USER CODE END Application */
        }
        """+"\n";

    public static Dictionary<string, string> Render(ProjectConfig project)
    {
        if (!IdfVersionSupport.TryResolve(project, out var profile, out string versionError))
            throw new InvalidOperationException(versionError);
        var peripherals = ConfigValidator.EffectivePeripherals(project);
        bool zigbee=peripherals.Any(p=>p.Kind=="Zigbee");
        bool customPartitions=ConfigValidator.EffectivePartitions(project).Count>0;
        var dependencies = new HashSet<string> { "freertos", profile.UsesGranularDriverComponents ? "esp_driver_gpio" : "driver" };
        foreach (var item in peripherals)
        {
            if(item.Kind=="Zigbee"){dependencies.Add("nvs_flash");continue;}
            if(item.Kind=="ULP"){dependencies.Add("ulp");continue;}
            if(item.Kind is "H264" or "USBDevice" ||item.Kind=="USB"&&profile.IsSixOrNewer)continue;
            string? advanced=AdvancedPeripheralGenerator.Component(item.Kind,profile);
            if(item.Kind=="SDMMC")dependencies.Add("sdmmc");
            if(item.Kind=="Ethernet")dependencies.UnionWith(["esp_netif","esp_event"]);
            if(item.Kind=="Thread")dependencies.UnionWith(["esp_netif","esp_event","nvs_flash","vfs"]);
            if(advanced is not null){dependencies.Add(advanced);continue;}
            if (!profile.UsesGranularDriverComponents)
            {
                if (item.Kind == "ADC") dependencies.Add("esp_adc");
                continue;
            }
            dependencies.Add(item.Kind switch
            {
                "UART" => "esp_driver_uart", "I2C" => "esp_driver_i2c", "SPI" => "esp_driver_spi",
                "ADC" => "esp_adc", "LEDC" => "esp_driver_ledc", "GPTimer" => "esp_driver_gptimer",
                _ => throw new InvalidOperationException("外设类型未实现")
            });
        }
        if (project.EnableWifi) dependencies.UnionWith(["esp_wifi","esp_event","esp_netif","nvs_flash"]);
        if (project.EnableBluetooth) dependencies.UnionWith(["bt","nvs_flash"]);
        if(project.EnableNvs)dependencies.Add("nvs_flash");
        if(project.Power.DynamicFrequency)dependencies.Add("esp_pm");
        if(project.Power.MipiLdoChannel>=1)dependencies.Add("esp_hw_support");
        if (project.Framework == ProjectFrameworks.PlatformIO && !ProjectFrameworks.SupportsPlatformIO(project.Target))
            throw new InvalidOperationException("PlatformIO 官方平台暂未提供当前芯片的开发板定义，请改用 ESP-IDF。");
        var files = new Dictionary<string,string>
        {
            ["main/main.c"] = MainSource,
            ["main/CMakeLists.txt"] = "idf_component_register(SRCS \"main.c\" INCLUDE_DIRS \".\" REQUIRES esp32mx_config)\n",
            ["CMakeLists.txt"] = project.Framework == ProjectFrameworks.PlatformIO
                ? "cmake_minimum_required(VERSION 3.16)\n" +
                  "include($ENV{IDF_PATH}/tools/cmake/project.cmake)\n" +
                  "project(" + project.Name + ")\n"
                : "cmake_minimum_required(VERSION 3.16)\n" +
                  "set(IDF_TARGET \"" + project.Target + "\" CACHE STRING \"Target chip\")\n" +
                  "file(MAKE_DIRECTORY \"${CMAKE_SOURCE_DIR}/.esp32mx\")\n" +
                  "set(SDKCONFIG \"${CMAKE_SOURCE_DIR}/.esp32mx/sdkconfig\")\n" +
                  "include($ENV{IDF_PATH}/tools/cmake/project.cmake)\n" +
                  "project(" + project.Name + ")\n",
            ["components/esp32mx_config/CMakeLists.txt"] = "idf_component_register(SRCS \"esp32mx.c\" INCLUDE_DIRS \"include\" REQUIRES " + string.Join(' ', dependencies.Order()) + ")\n",
            ["components/esp32mx_config/include/esp32mx.h"] = RenderHeader(project,peripherals),
            ["sdkconfig.defaults"] = RenderDefaults(project, profile),
            ["components/esp32mx_config/esp32mx.c"] = RenderC(project, peripherals, profile)
        };
        if(peripherals.FirstOrDefault(p=>p.Kind=="ULP") is { } ulp)
        {
            bool fsm=PeripheralCatalog.UlpArchitecture(project.Target)=="FSM";
            string source=fsm?"ulp/main.S":"ulp/main.c";
            files["components/esp32mx_config/"+source]=UlpGenerator.Source(project,ulp);
            if(!fsm)files["components/esp32mx_config/ulp/user.c"]="void esp32mx_ulp_step(void)\n{\n    // Add low-power application logic here. / 在此编写低功耗业务逻辑。\n}\n";
            files["components/esp32mx_config/CMakeLists.txt"]+=$"\nulp_embed_binary(ulp_esp32mx \"{source}{(fsm?"":";ulp/user.c")}\" \"esp32mx.c\")\n";
        }
        if (project.Framework == ProjectFrameworks.PlatformIO)
        {
            string board = ProjectFrameworks.PlatformIOBoard(project.Target) ?? throw new InvalidOperationException("当前芯片没有 PlatformIO 开发板映射。");
            var ini = new List<string>
            {
                "[platformio]",
                "src_dir = main",
                "",
                "[env:" + board + "]",
                "platform = " + ProjectFrameworks.PlatformIoPlatform,
                "board = " + board,
                "framework = espidf",
                "monitor_speed = 115200"
            };
            if (customPartitions) ini.Add("board_build.partitions = partitions.csv");
            files["platformio.ini"] = string.Join('\n', ini) + "\n";
        }
        if (customPartitions)
            files["partitions.csv"] = "# Name, Type, SubType, Offset, Size, Flags\n" + string.Join('\n', ConfigValidator.LayoutPartitions(project).Select(p =>
                $"{p.Partition.Name},{p.Partition.Type},{p.Partition.Subtype},0x{p.Start:x},0x{p.Size:x},{p.Partition.Flags}")) + "\n";
        var components=project.Components.ToDictionary(c=>c.Name,c=>c.Version);
        if(zigbee){components.TryAdd("espressif/esp-zigbee-lib","~1.6.0");components.TryAdd("espressif/esp-zboss-lib","~1.6.0");}
        if(peripherals.Any(p=>p.Kind=="H264"))components.TryAdd("espressif/esp_h264","^1.5.2");
        if(peripherals.Any(p=>p.Kind=="USBDevice"))components.TryAdd("espressif/esp_tinyusb","^2.0.0");
        if(profile.IsSixOrNewer&&peripherals.Any(p=>p.Kind=="USB"))components.TryAdd("espressif/usb","^1.7.0");
        if(components.Count>0)files["components/esp32mx_config/idf_component.yml"]="dependencies:\n"+string.Join('\n',components.OrderBy(c=>c.Key).Select(c=>$"  {c.Key}: \"{c.Value}\""))+"\n";
        AddEngineeringFiles(project,files);
        foreach(string path in files.Keys.ToArray())
        {
            string purpose=path switch
            {
                "main/main.c"=>"Application entry point and user code / 主程序入口与用户业务代码",
                "main/CMakeLists.txt"=>"Application component build configuration / 应用组件构建配置",
                "components/esp32mx_config/esp32mx.c"=>"Hardware and system initialization / 硬件与系统初始化",
                "components/esp32mx_config/include/esp32mx.h"=>"Public initialization API and peripheral handles / 初始化接口和外设句柄",
                "components/esp32mx_config/ulp/user.c"=>"Low-power application extension / 低功耗用户程序扩展",
                "components/esp32mx_config/ulp/main.c" or "components/esp32mx_config/ulp/main.S"=>"Low-power processor entry point / 低功耗处理器程序入口",
                "sdkconfig.defaults"=>"ESP-IDF project defaults / ESP-IDF 默认工程配置",
                "partitions.csv"=>"Flash partition layout / Flash 分区布局",
                "platformio.ini"=>"PlatformIO project configuration / PlatformIO 工程配置",
                "components/esp32mx_config/idf_component.yml"=>"Managed component dependencies / 组件依赖",
                "components/esp32mx_config/esp32mx_board.c" or "components/esp32mx_config/include/esp32mx_board.h"=>"Board support and device drivers / 板级驱动接口",
                "components/esp32mx_config/esp32mx_app.c"=>"Generated periodic business functions / 自动生成业务功能",
                "components/esp32mx_config/mx_logic.c"=>"Portable application logic / 可移植业务程序",
                "components/esp32mx_config/include/mx_logic_port.h"=>"Portable platform interface / 跨平台设备接口",
                "components/esp32mx_config/mx_logic_port.c"=>"ESP-IDF implementation of device interface / ESP-IDF 设备接口",
                "components/esp32mx_config/mx_logic_extension.c"=>"AI-generated portable C extension / AI 生成的可移植 C 扩展",
                "components/esp32mx_config/esp32mx_hil.c"=>"Opt-in hardware test agent / 可选在环测试代理",
                "components/esp32mx_config/esp32mx_timing.c" or "components/esp32mx_config/include/esp32mx_timing.h"=>"RTOS timing measurements / RTOS 时序测量",
                _=>"Project build configuration / 工程构建配置"
            };
            files[path]=FileHeader(path,purpose)+files[path];
        }
        files["configuration-report.md"]=ConfigurationReport.Render(project);
        return files;
    }

    private static void AddEngineeringFiles(ProjectConfig project,Dictionary<string,string> files)
    {
        const string component="components/esp32mx_config/",cmake=component+"CMakeLists.txt";
        List<string> sources=[];List<string> entry=[];List<string> prototypes=[];
        if(project.BoardDevices.Count>0||project.Firmware is not null)
        {
            var (header,source)=BoardSupport.Render(project);
            files[component+"include/esp32mx_board.h"]=header;files[component+"esp32mx_board.c"]=source;sources.Add("esp32mx_board.c");
        }
        if(project.ApplicationActions.Count>0)
        {
            files[component+"esp32mx_app.c"]=BoardSupport.RenderApplication(project);sources.Add("esp32mx_app.c");
            entry.Add("ESP_ERROR_CHECK(esp32mx_application_start());");prototypes.Add("esp_err_t esp32mx_application_start(void);");
        }
        if(project.Firmware is not null)
        {
            foreach(var file in PortableFirmwareGenerator.RenderPortable(project))
            {
                files[component+(file.Key.EndsWith(".h")?"include/":"")+file.Key]=file.Value;
                if(file.Key.EndsWith(".c"))sources.Add(file.Key);
            }
            files[component+"mx_logic_port.c"]=PortableFirmwareGenerator.RenderEspPort(project);
            sources.Add("mx_logic_port.c");
            prototypes.Add("esp_err_t esp32mx_logic_start(void);");
            entry.Add("ESP_ERROR_CHECK(esp32mx_logic_start());");
        }
        if(project.Tasks.Any(t=>t.PeriodMs>0))
        {
            var (header,source)=RtosTiming.Render(project);files[component+"include/esp32mx_timing.h"]=header;files[component+"esp32mx_timing.c"]=source;sources.Add("esp32mx_timing.c");
        }
        if(project.Verification.EnableTargetAgent)
        {
            files[component+"esp32mx_hil.c"]=HardwareVerification.RenderAgent(project);sources.Add("esp32mx_hil.c");
            entry.Add("ESP_ERROR_CHECK(esp32mx_target_test_start());");prototypes.Add("esp_err_t esp32mx_target_test_start(void);");
        }
        if(sources.Count>0)
        {
            files[cmake]=files[cmake].Replace("SRCS \"esp32mx.c\"","SRCS \"esp32mx.c\" "+string.Join(' ',sources.Select(s=>"\""+s+"\"")));
            if(project.ApplicationActions.Count>0||project.Firmware is not null||project.Tasks.Any(t=>t.PeriodMs>0))files[cmake]=files[cmake].Replace(" REQUIRES "," REQUIRES esp_timer ");
        }
        if(entry.Count>0)
        {
            files["main/main.c"]=files["main/main.c"].Replace("#include \"esp32mx.h\"","#include \"esp32mx.h\"\n#include \"esp_err.h\"\n"+string.Join('\n',prototypes)).Replace("    esp32mx_init();","    esp32mx_init();\n    "+string.Join("\n    ",entry));
        }
    }

    private static string RenderHeader(ProjectConfig project,IReadOnlyList<PeripheralConfig> peripherals)
    {
        var includes = new SortedSet<string>();
        var declarations = new List<string>();
        var pinNames=project.Pins.Where(p=>!string.IsNullOrWhiteSpace(p.Label)).Select(p=>(p.Pin,Name:System.Text.RegularExpressions.Regex.Replace(p.Label.ToUpperInvariant(),"[^A-Z0-9]+","_").Trim('_'))).Where(p=>p.Name.Length>0).ToArray();
        var usedNames=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pin in pinNames.OrderBy(p=>p.Pin))
        {
            string name=pinNames.Count(p=>p.Name==pin.Name)==1?pin.Name:pin.Name+"_GPIO"+pin.Pin;
            while(!usedNames.Add(name))name+="_GPIO"+pin.Pin;
            declarations.Add($"#define ESP32MX_GPIO_{name} {pin.Pin}");
        }
        foreach (var p in peripherals)
        {
            string id = p.Instance.ToLowerInvariant();
            switch (p.Kind)
            {
                case "UART": UartDmaGenerator.Header(p,includes,declarations);break;
                case "I2C":
                    if(ConfigValidator.Number(p,"Role",0)==1){includes.Add("driver/i2c_slave.h");declarations.Add($"extern i2c_slave_dev_handle_t mx_{id};");}
                    else {includes.Add("driver/i2c_master.h"); declarations.Add($"extern i2c_master_bus_handle_t mx_{id};"); declarations.Add($"extern i2c_master_dev_handle_t mx_{id}_device;");foreach(var device in p.Devices)declarations.Add($"extern i2c_master_dev_handle_t mx_{id}_dev_{device.Name};");}
                    break;
                case "SPI":
                    if(ConfigValidator.Number(p,"Role",0)==1)includes.Add("driver/spi_slave.h");
                    else {includes.Add("driver/spi_master.h");declarations.Add($"extern spi_device_handle_t mx_{id};");foreach(var device in p.Devices)declarations.Add($"extern spi_device_handle_t mx_{id}_dev_{device.Name};");}
                    break;
                case "ADC":
                    if(ConfigValidator.Number(p,"Continuous",0)==1){includes.Add("esp_adc/adc_continuous.h");declarations.Add($"extern adc_continuous_handle_t mx_{id};");}
                    else {includes.Add("esp_adc/adc_oneshot.h"); declarations.Add($"extern adc_oneshot_unit_handle_t mx_{id};");}
                    if(ConfigValidator.Number(p,"Calibration",0)==1){includes.Add("esp_adc/adc_cali.h");foreach(var pin in project.Pins.Where(a=>a.Function.StartsWith(p.Instance+"_CH")))declarations.Add($"extern adc_cali_handle_t mx_{id}_ch{pin.Function.Split("CH")[1]}_cali;");}
                    break;
                case "GPTimer": includes.Add("driver/gptimer.h"); declarations.Add($"extern gptimer_handle_t mx_{id};"); break;
                default:
                    AdvancedPeripheralGenerator.Header(p,includes,declarations);
                    if(p.Kind=="Touch")foreach(var pin in project.Pins.Where(a=>a.Function.StartsWith(p.Instance+"_CH")))declarations.Add($"extern touch_channel_handle_t mx_{id}_ch{pin.Function.Split("CH")[1]};");
                    if(p.Kind=="I2S"&&ConfigValidator.Number(p,"Direction",0)==2)declarations.Add($"extern i2s_chan_handle_t mx_{id}_rx;");
                    if(p.Kind=="MIPI_DSI"){declarations.Add($"extern esp_lcd_panel_io_handle_t mx_{id}_dbi;");if(ConfigValidator.Number(p,"Dpi",0)==1)declarations.Add($"extern esp_lcd_panel_handle_t mx_{id}_dpi;");}
                    break;
            }
        }
        foreach(var item in project.RtosObjects)
        {
            var (header,type)=SystemConfiguration.RtosBinding(item.Kind);
            includes.Add("freertos/FreeRTOS.h");includes.Add(header);declarations.Add($"extern {type} mx_rtos_{item.Name};");
            if(item.Kind=="Timer")declarations.Add($"void esp32mx_timer_{item.Name}(TimerHandle_t timer);");
        }
        if(project.Power.SleepMode!="None")declarations.Add("void esp32mx_enter_sleep(void);");
        return "#pragma once\n" + string.Join('\n', includes.Select(h => "#include \"" + h + "\"")) +
            "\n#ifdef __cplusplus\nextern \"C\" {\n#endif\nvoid esp32mx_init(void);\nvoid esp32mx_gpio_interrupt(int gpio);\n" +
            string.Join('\n', declarations) + "\n/* USER CODE BEGIN PublicDeclarations / 用户声明 */\n/* USER CODE END PublicDeclarations */\n#ifdef __cplusplus\n}\n#endif\n";
    }

    private static string RenderDefaults(ProjectConfig p, IdfVersionProfile profile)
    {
        var config = new Dictionary<string,string>(p.Kconfig)
        {
            [$"CONFIG_ESP_DEFAULT_CPU_FREQ_MHZ_{p.CpuFrequencyMHz}"] = "y",
            [$"CONFIG_ESPTOOLPY_FLASHSIZE_{p.FlashSizeMb}MB"] = "y"
        };
        if(p.Pins.Any(pin=>DedicatedPinFunctions.IsCrystal(pin.Function)))
            config["CONFIG_RTC_CLK_SRC_EXT_CRYS"]="y";
        if(PackageCatalog.ForProject(p).OctalFlashRequired)
        {
            config["CONFIG_ESPTOOLPY_OCT_FLASH"]="y";
            config["CONFIG_ESPTOOLPY_FLASHMODE_OPI"]="y";
            config["CONFIG_ESPTOOLPY_FLASH_SAMPLE_MODE_DTR"]="y";
        }
        if (ConfigValidator.EffectivePartitions(p).Count > 0)
        {
            config["CONFIG_PARTITION_TABLE_CUSTOM"] = "y";
            config["CONFIG_PARTITION_TABLE_CUSTOM_FILENAME"] = "\"partitions.csv\"";
        }
        if (p.EnableBluetooth)
        {
            config["CONFIG_BT_ENABLED"] = "y";
            if(p.Wireless.BluetoothMode=="Classic")
            {
                config["CONFIG_BT_BLUEDROID_ENABLED"]="y";config["CONFIG_BT_NIMBLE_ENABLED"]="n";config["CONFIG_BT_CLASSIC_ENABLED"]="y";config["CONFIG_BT_SPP_ENABLED"]="y";
                if(p.Target=="esp32")config["CONFIG_BTDM_CTRL_MODE_BR_EDR_ONLY"]="y";
            }
            else {config["CONFIG_BT_NIMBLE_ENABLED"] = "y";config["CONFIG_BT_BLUEDROID_ENABLED"]="n";}
        }
        if(ConfigValidator.EffectivePeripherals(p).Any(item=>item.Kind=="IEEE802154"))config["CONFIG_IEEE802154_ENABLED"]="y";
        if(ConfigValidator.EffectivePeripherals(p).Any(item=>item.Kind=="USBDevice"))config["CONFIG_TINYUSB_CDC_ENABLED"]="y";
        var thread=ConfigValidator.EffectivePeripherals(p).FirstOrDefault(item=>item.Kind=="Thread");
        if(thread is not null)
        {
            config["CONFIG_OPENTHREAD_ENABLED"]="y";config["CONFIG_OPENTHREAD_RADIO_NATIVE"]="y";config[ConfigValidator.Number(thread,"FullDevice",1)==1?"CONFIG_OPENTHREAD_FTD":"CONFIG_OPENTHREAD_MTD"]="y";
            config["CONFIG_OPENTHREAD_NETWORK_CHANNEL"]=ConfigValidator.Number(thread,"Channel",15).ToString();config["CONFIG_OPENTHREAD_NETWORK_PANID"]=$"0x{ConfigValidator.Number(thread,"PanId",4660):x4}";
        }
        var zigbee=ConfigValidator.EffectivePeripherals(p).FirstOrDefault(item=>item.Kind=="Zigbee");
        if(zigbee is not null)
        {
            config["CONFIG_ZB_ENABLED"]="y";config[ConfigValidator.Number(zigbee,"Role",0)==0?"CONFIG_ZB_ZED":"CONFIG_ZB_ZCZR"]="y";
            config["CONFIG_MBEDTLS_HARDWARE_AES"]="n";config["CONFIG_MBEDTLS_HARDWARE_MPI"]="n";config["CONFIG_MBEDTLS_HARDWARE_SHA"]="n";config["CONFIG_MBEDTLS_CMAC_C"]="y";config["CONFIG_MBEDTLS_SSL_PROTO_DTLS"]="y";config["CONFIG_MBEDTLS_KEY_EXCHANGE_ECJPAKE"]="y";config["CONFIG_MBEDTLS_ECJPAKE_C"]="y";
        }
        if(ConfigValidator.EffectivePeripherals(p).FirstOrDefault(item=>item.Kind=="ULP") is { } ulp)
        {
            config["CONFIG_ULP_COPROC_ENABLED"]="y";config["CONFIG_ULP_COPROC_TYPE_"+PeripheralCatalog.UlpArchitecture(p.Target)]="y";
            config["CONFIG_ULP_COPROC_RESERVE_MEM"]=ConfigValidator.Number(ulp,"ReserveBytes",4096).ToString();
        }
        if(p.Power.DynamicFrequency)config["CONFIG_PM_ENABLE"]="y";
        if(p.Power.AutomaticLightSleep)config["CONFIG_FREERTOS_USE_TICKLESS_IDLE"]="y";
        if(p.Watchdog.Configure)
        {
            var watchdog=p.Watchdog;
            config["CONFIG_ESP_INT_WDT"]=watchdog.InterruptEnabled?"y":"n";
            if(watchdog.InterruptEnabled)config["CONFIG_ESP_INT_WDT_TIMEOUT_MS"]=watchdog.InterruptTimeoutMs.ToString();
            config["CONFIG_ESP_TASK_WDT_EN"]=watchdog.TaskEnabled?"y":"n";
            config["CONFIG_ESP_TASK_WDT_INIT"]=watchdog.TaskEnabled?"y":"n";
            if(watchdog.TaskEnabled){config["CONFIG_ESP_TASK_WDT_TIMEOUT_S"]=watchdog.TaskTimeoutSeconds.ToString();config["CONFIG_ESP_TASK_WDT_PANIC"]=watchdog.TaskPanic?"y":"n";}
        }
        if(p.EnablePsram)
        {
            config["CONFIG_SPIRAM"]="y";
            if(p.Target=="esp32s3")config[(p.OctalMemory||PackageCatalog.ForProject(p).OctalMemoryRequired)?"CONFIG_SPIRAM_MODE_OCT":"CONFIG_SPIRAM_MODE_QUAD"]="y";
        }
        if (profile.IsSixOrNewer) config["CONFIG_COMPILER_DISABLE_DEFAULT_ERRORS"] = "y";
        return $"# Generated by ESP32CubeMX for ESP-IDF {profile.Version}.\n" + string.Join('\n', config.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")) + "\n";
    }

    private static string RenderC(ProjectConfig project, IReadOnlyList<PeripheralConfig> peripherals, IdfVersionProfile profile)
    {
        var includes = new SortedSet<string> { "esp32mx.h", "esp_err.h", "driver/gpio.h", "freertos/FreeRTOS.h", "freertos/idf_additions.h", "freertos/task.h", "stdint.h" };
        var declarations = new StringBuilder();
        var initialization = new StringBuilder();
        void Add(string text) => initialization.AppendLine("    " + text);
        int Pin(string instance, string signal) => project.Pins.FirstOrDefault(p => p.Function == instance + "_" + signal)?.Pin ?? -1;
        int Param(PeripheralConfig p, string key, int fallback) => ConfigValidator.Number(p, key, fallback);
        if(project.EnableWifi||peripherals.Any(p=>p.Kind is "Ethernet" or "Thread"))
        {
            includes.UnionWith(["esp_netif.h","esp_event.h"]);Add("ESP_ERROR_CHECK(esp_netif_init());");Add("ESP_ERROR_CHECK(esp_event_loop_create_default());");
        }
        if(project.EnableWifi||project.EnableBluetooth||project.EnableNvs||peripherals.Any(p=>p.Kind is "Thread" or "Zigbee"))
        {
            includes.Add("nvs_flash.h");Add("ESP_ERROR_CHECK(nvs_flash_init());");
        }
        SystemConfiguration.RenderPower(project,profile,includes,declarations,Add);
        var gpio = project.Pins.Where(p => p.Function.StartsWith("GPIO_")).ToArray();
        if (gpio.Any(p => p.Function == "GPIO_Interrupt"))
        {
            declarations.AppendLine("__attribute__((weak)) void esp32mx_gpio_interrupt(int gpio) { (void)gpio; }");
            declarations.AppendLine("static void gpio_isr(void *arg) { esp32mx_gpio_interrupt((int)(intptr_t)arg); }");
            if(project.GpioInterruptPriority>0)includes.Add("esp_intr_alloc.h");
            Add($"ESP_ERROR_CHECK(gpio_install_isr_service({(project.GpioInterruptPriority==0?"0":$"ESP_INTR_FLAG_LEVEL{project.GpioInterruptPriority}")}));");
        }
        else declarations.AppendLine("__attribute__((weak)) void esp32mx_gpio_interrupt(int gpio) { (void)gpio; }");
        foreach (var pin in gpio)
        {
            if(pin.Function.StartsWith("GPIO_RTC_"))
            {
                includes.Add("driver/rtc_io.h");
                string rtcMode=pin.Function switch {"GPIO_RTC_Output"=>"OUTPUT_ONLY","GPIO_RTC_InputOutput"=>"INPUT_OUTPUT","GPIO_RTC_OpenDrain"=>"INPUT_OUTPUT_OD",_=>"INPUT_ONLY"};
                Add($"ESP_ERROR_CHECK(rtc_gpio_init({pin.Pin}));");
                if(rtcMode!="INPUT_ONLY")Add($"ESP_ERROR_CHECK(rtc_gpio_set_level({pin.Pin}, {(pin.InitialHigh?1:0)}));");
                Add($"ESP_ERROR_CHECK(rtc_gpio_set_direction({pin.Pin}, RTC_GPIO_MODE_{rtcMode}));");
                if(ChipCatalog.Get(project.Target).Pins.First(p=>p.Number==pin.Pin).HasPull)
                {
                    Add($"ESP_ERROR_CHECK(rtc_gpio_pullup_{(pin.PullUp?"en":"dis")}({pin.Pin}));");
                    Add($"ESP_ERROR_CHECK(rtc_gpio_pulldown_{(pin.PullDown?"en":"dis")}({pin.Pin}));");
                }
                if(rtcMode!="INPUT_ONLY"&&pin.DriveStrength>=0)Add($"ESP_ERROR_CHECK(rtc_gpio_set_drive_capability({pin.Pin}, (gpio_drive_cap_t){pin.DriveStrength}));");
                if(pin.Hold)Add($"ESP_ERROR_CHECK(rtc_gpio_hold_en({pin.Pin}));");
                continue;
            }
            string mode = pin.Function switch
            {
                "GPIO_Output" => "GPIO_MODE_OUTPUT", "GPIO_OpenDrain" => "GPIO_MODE_INPUT_OUTPUT_OD",
                "GPIO_InputOutput" => "GPIO_MODE_INPUT_OUTPUT", _ => "GPIO_MODE_INPUT"
            };
            string trigger = pin.Function == "GPIO_Interrupt" ? pin.InterruptMode switch {"Rising"=>"GPIO_INTR_POSEDGE","Falling"=>"GPIO_INTR_NEGEDGE","Low"=>"GPIO_INTR_LOW_LEVEL","High"=>"GPIO_INTR_HIGH_LEVEL",_=>"GPIO_INTR_ANYEDGE"} : "GPIO_INTR_DISABLE";
            if (mode != "GPIO_MODE_INPUT") Add($"ESP_ERROR_CHECK(gpio_set_level({pin.Pin}, {pin.InitialHigh switch {true=>1,false=>0}}));");
            Add($"gpio_config_t gpio_{pin.Pin} = {{ .pin_bit_mask = (1ULL << {pin.Pin}), .mode = {mode}, .pull_up_en = {Bool(pin.PullUp)}, .pull_down_en = {Bool(pin.PullDown)}, .intr_type = {trigger} }};");
            Add($"ESP_ERROR_CHECK(gpio_config(&gpio_{pin.Pin}));");
            if(mode!="GPIO_MODE_INPUT" && pin.DriveStrength>=0) Add($"ESP_ERROR_CHECK(gpio_set_drive_capability({pin.Pin}, (gpio_drive_cap_t){pin.DriveStrength}));");
            if(pin.Hold)Add($"ESP_ERROR_CHECK(gpio_hold_en({pin.Pin}));");
            if (pin.Function == "GPIO_Interrupt") Add($"ESP_ERROR_CHECK(gpio_isr_handler_add({pin.Pin}, gpio_isr, (void *)(intptr_t){pin.Pin}));");
        }
        foreach (var p in peripherals.OrderBy(p=>p.Kind switch{"ULP"=>3,"ISP"=>2,"RMTTX" or "RMTRX"=>0,_=>1})
                     .ThenByDescending(p=>p.Kind is "RMTTX" or "RMTRX" ? Param(p,"Dma",0):0))
        {
            string id = p.Instance.ToLowerInvariant();
            int index = int.Parse(p.Instance[p.Kind.Length..]);
            switch (p.Kind)
            {
                case "UART":
                    includes.Add("driver/uart.h");
                    string parity = Param(p,"Parity",0) switch { 1 => "UART_PARITY_EVEN", 2 => "UART_PARITY_ODD", _ => "UART_PARITY_DISABLE" };
                    string flow = (Pin(p.Instance,"RTS")>=0,Pin(p.Instance,"CTS")>=0) switch { (true,true)=>"UART_HW_FLOWCTRL_CTS_RTS",(true,false)=>"UART_HW_FLOWCTRL_RTS",(false,true)=>"UART_HW_FLOWCTRL_CTS",_=>"UART_HW_FLOWCTRL_DISABLE" };
                    Add($"uart_config_t {id}_cfg = {{ .baud_rate = {Param(p,"BaudRate",115200)}, .data_bits = UART_DATA_{Param(p,"DataBits",8)}_BITS, .parity = {parity}, .stop_bits = UART_STOP_BITS_{Param(p,"StopBits",1)}, .flow_ctrl = {flow}, .rx_flow_ctrl_thresh = 64, .source_clk = {ClockCatalog.Resolve(project,p,"UART_SCLK_DEFAULT")} }};");
                    Add($"ESP_ERROR_CHECK(uart_param_config(UART_NUM_{index}, &{id}_cfg));");
                    Add($"ESP_ERROR_CHECK(uart_set_pin(UART_NUM_{index}, {Pin(p.Instance,"TX")}, {Pin(p.Instance,"RX")}, {Pin(p.Instance,"RTS")}, {Pin(p.Instance,"CTS")}));");
                    if(Param(p,"DmaMode",0)>0)
                        UartDmaGenerator.Render(p,index,includes,declarations,Add);
                    else
                    {
                        int priority=Param(p,"InterruptPriority",0);
                        if(priority>0)includes.Add("esp_intr_alloc.h");
                        Add($"ESP_ERROR_CHECK(uart_driver_install(UART_NUM_{index}, {Param(p,"RxBuffer",1024)}, {Param(p,"TxBuffer",0)}, 0, NULL, {(priority==0?"0":$"ESP_INTR_FLAG_LEVEL{priority}")}));");
                        if(Param(p,"Rs485",0)==1)Add($"ESP_ERROR_CHECK(uart_set_mode(UART_NUM_{index}, UART_MODE_RS485_HALF_DUPLEX));");
                    }
                    break;
                case "I2C":
                    if(Param(p,"Role",0)==1)
                    {
                        includes.Add("driver/i2c_slave.h");declarations.AppendLine($"i2c_slave_dev_handle_t mx_{id};");
                        Add($"i2c_slave_config_t {id}_cfg = {{ .i2c_port = {index}, .sda_io_num = {Pin(p.Instance,"SDA")}, .scl_io_num = {Pin(p.Instance,"SCL")}, .clk_source = {ClockCatalog.Resolve(project,p,"I2C_CLK_SRC_DEFAULT")}, .send_buf_depth = {Param(p,"SlaveBuffer",128)}, .slave_addr = {Param(p,"DeviceAddress",80)}, .addr_bit_len = I2C_ADDR_BIT_LEN_7 }};");
                        if(profile.IsSixOrNewer)Add($"{id}_cfg.receive_buf_depth = {Param(p,"SlaveBuffer",128)};");
                        else {Add("#if CONFIG_I2C_ENABLE_SLAVE_DRIVER_VERSION_2");Add($"{id}_cfg.receive_buf_depth = {Param(p,"SlaveBuffer",128)};");Add("#endif");}
                        Add($"ESP_ERROR_CHECK(i2c_new_slave_device(&{id}_cfg, &mx_{id}));");break;
                    }
                    includes.Add("driver/i2c_master.h");
                    declarations.AppendLine($"i2c_master_bus_handle_t mx_{id};");
                    declarations.AppendLine($"i2c_master_dev_handle_t mx_{id}_device;");
                    Add($"i2c_master_bus_config_t {id}_cfg = {{ .i2c_port = {index}, .sda_io_num = {Pin(p.Instance,"SDA")}, .scl_io_num = {Pin(p.Instance,"SCL")}, .clk_source = {ClockCatalog.Resolve(project,p,"I2C_CLK_SRC_DEFAULT")}, .glitch_ignore_cnt = {Param(p,"GlitchFilter",7)}, .flags.enable_internal_pullup = {Bool(project.Pins.Any(a => a.Function.StartsWith(p.Instance + "_") && a.PullUp))} }};");
                    Add($"ESP_ERROR_CHECK(i2c_new_master_bus(&{id}_cfg, &mx_{id}));");
                    Add($"i2c_device_config_t {id}_device = {{ .dev_addr_length = I2C_ADDR_BIT_LEN_7, .device_address = {Param(p,"DeviceAddress",80)}, .scl_speed_hz = {Param(p,"SpeedHz",100000)} }};");
                    Add($"ESP_ERROR_CHECK(i2c_master_bus_add_device(mx_{id}, &{id}_device, &mx_{id}_device));");
                    foreach(var device in p.Devices)
                    {
                        string dev=id+"_dev_"+device.Name;declarations.AppendLine($"i2c_master_dev_handle_t mx_{dev};");
                        Add($"i2c_device_config_t {dev}_cfg = {{ .dev_addr_length = I2C_ADDR_BIT_LEN_{(device.TenBitAddress?10:7)}, .device_address = {device.Address}, .scl_speed_hz = {device.SpeedHz} }};");
                        Add($"ESP_ERROR_CHECK(i2c_master_bus_add_device(mx_{id}, &{dev}_cfg, &mx_{dev}));");
                    }
                    break;
                case "SPI":
                    Add($"spi_bus_config_t {id}_cfg = {{ .mosi_io_num = {Pin(p.Instance,"MOSI")}, .miso_io_num = {Pin(p.Instance,"MISO")}, .sclk_io_num = {Pin(p.Instance,"SCLK")}, .quadwp_io_num = -1, .quadhd_io_num = -1, .max_transfer_sz = {Param(p,"TransferSize",4096)} }};");
                    if(Param(p,"Role",0)==1)
                    {
                        includes.Add("driver/spi_slave.h");
                        Add($"spi_slave_interface_config_t {id}_dev = {{ .spics_io_num = {Pin(p.Instance,"CS")}, .mode = {Param(p,"Mode",0)}, .queue_size = {Param(p,"QueueSize",4)} }};");
                        Add($"ESP_ERROR_CHECK(spi_slave_initialize(SPI{index}_HOST, &{id}_cfg, &{id}_dev, {(Param(p,"Dma",1)==1?"SPI_DMA_CH_AUTO":"SPI_DMA_DISABLED")}));");break;
                    }
                    includes.Add("driver/spi_master.h");
                    declarations.AppendLine($"spi_device_handle_t mx_{id};");
                    Add($"ESP_ERROR_CHECK(spi_bus_initialize(SPI{index}_HOST, &{id}_cfg, {(Param(p,"Dma",1)==1?"SPI_DMA_CH_AUTO":"SPI_DMA_DISABLED")}));");
                    string spiClock=p.ClockSource.Length>0?$".clock_source = {ClockCatalog.Resolve(project,p,"SPI_CLK_SRC_DEFAULT")}, ":"";
                    Add($"spi_device_interface_config_t {id}_dev = {{ {spiClock}.clock_speed_hz = {Param(p,"ClockHz",1000000)}, .mode = {Param(p,"Mode",0)}, .spics_io_num = {Pin(p.Instance,"CS")}, .queue_size = {Param(p,"QueueSize",4)} }};");
                    Add($"ESP_ERROR_CHECK(spi_bus_add_device(SPI{index}_HOST, &{id}_dev, &mx_{id}));");
                    foreach(var device in p.Devices)
                    {
                        string dev=id+"_dev_"+device.Name;declarations.AppendLine($"spi_device_handle_t mx_{dev};");
                        Add($"spi_device_interface_config_t {dev}_cfg = {{ {spiClock}.clock_speed_hz = {device.SpeedHz}, .mode = {device.Mode}, .spics_io_num = {Pin(p.Instance,"CS"+device.ChipSelect)}, .queue_size = {Param(p,"QueueSize",4)} }};");
                        Add($"ESP_ERROR_CHECK(spi_bus_add_device(SPI{index}_HOST, &{dev}_cfg, &mx_{dev}));");
                    }
                    break;
                case "ADC":
                    string attenuation=Param(p,"Attenuation",3) switch {0=>"ADC_ATTEN_DB_0",1=>"ADC_ATTEN_DB_2_5",2=>"ADC_ATTEN_DB_6",_=>"ADC_ATTEN_DB_12"};
                    if(Param(p,"Calibration",0)==1)
                    {
                        includes.Add("esp_adc/adc_cali.h");includes.Add("esp_adc/adc_cali_scheme.h");
                        foreach(var pin in project.Pins.Where(a=>a.Function.StartsWith(p.Instance+"_CH")))
                        {
                            string channel=pin.Function.Split("CH")[1],cal=id+"_ch"+channel+"_cali";
                            declarations.AppendLine($"adc_cali_handle_t mx_{cal};");
                            Add("#if ADC_CALI_SCHEME_CURVE_FITTING_SUPPORTED");
                            Add($"adc_cali_curve_fitting_config_t {cal}_cfg = {{ .unit_id = ADC_UNIT_{index}, .chan = ADC_CHANNEL_{channel}, .atten = {attenuation}, .bitwidth = ADC_BITWIDTH_DEFAULT }};");
                            Add($"ESP_ERROR_CHECK(adc_cali_create_scheme_curve_fitting(&{cal}_cfg, &mx_{cal}));");
                            Add("#elif ADC_CALI_SCHEME_LINE_FITTING_SUPPORTED");
                            Add($"adc_cali_line_fitting_config_t {cal}_cfg = {{ .unit_id = ADC_UNIT_{index}, .atten = {attenuation}, .bitwidth = ADC_BITWIDTH_DEFAULT{(project.Target=="esp32"?", .default_vref = 1100":"")} }};");
                            Add($"ESP_ERROR_CHECK(adc_cali_create_scheme_line_fitting(&{cal}_cfg, &mx_{cal}));");
                            Add("#else");Add("#error \"ADC calibration scheme unavailable for this target\"");Add("#endif");
                        }
                    }
                    if(Param(p,"Continuous",0)==1)
                    {
                        includes.Add("esp_adc/adc_continuous.h");includes.Add("soc/soc_caps.h");declarations.AppendLine($"adc_continuous_handle_t mx_{id};");
                        var channels=project.Pins.Where(a=>a.Function.StartsWith(p.Instance+"_CH")).ToArray();
                        Add($"adc_continuous_handle_cfg_t {id}_handle_cfg = {{ .max_store_buf_size = {Param(p,"PoolBytes",4096)}, .conv_frame_size = {Param(p,"FrameBytes",256)} }};");
                        Add($"ESP_ERROR_CHECK(adc_continuous_new_handle(&{id}_handle_cfg, &mx_{id}));");
                        Add($"adc_digi_pattern_config_t {id}_pattern[] = {{");
                        foreach(var channel in channels)Add($"    {{ .atten = {attenuation}, .channel = ADC_CHANNEL_{channel.Function.Split("CH")[1]}, .unit = ADC_UNIT_{index}, .bit_width = SOC_ADC_DIGI_MAX_BITWIDTH }},");
                        Add("};");
                        string format=profile.Numeric<new Version(5,5)?$", .format = ADC_DIGI_OUTPUT_FORMAT_TYPE{(project.Target is "esp32" or "esp32s2"?1:2)}":"";
                        Add($"adc_continuous_config_t {id}_cfg = {{ .pattern_num = {channels.Length}, .adc_pattern = {id}_pattern, .sample_freq_hz = {Param(p,"SampleRate",20000)}, .conv_mode = ADC_CONV_SINGLE_UNIT_{index}{format} }};");
                        Add($"ESP_ERROR_CHECK(adc_continuous_config(mx_{id}, &{id}_cfg));");
                        Add($"ESP_ERROR_CHECK(adc_continuous_start(mx_{id}));");break;
                    }
                    includes.Add("esp_adc/adc_oneshot.h");
                    declarations.AppendLine($"adc_oneshot_unit_handle_t mx_{id};");
                    Add($"adc_oneshot_unit_init_cfg_t {id}_cfg = {{ .unit_id = ADC_UNIT_{index} }};");
                    Add($"ESP_ERROR_CHECK(adc_oneshot_new_unit(&{id}_cfg, &mx_{id}));");
                    Add($"adc_oneshot_chan_cfg_t {id}_channel = {{ .atten = {attenuation}, .bitwidth = ADC_BITWIDTH_DEFAULT }};");
                    foreach (var pin in project.Pins.Where(a => a.Function.StartsWith(p.Instance + "_CH")))
                        Add($"ESP_ERROR_CHECK(adc_oneshot_config_channel(mx_{id}, ADC_CHANNEL_{pin.Function.Split("CH")[1]}, &{id}_channel));");
                    break;
                case "LEDC":
                    includes.Add("driver/ledc.h");
                    int bits = Param(p,"ResolutionBits",10), timer = ConfigValidator.LedcTimer(p);
                    int duty = (int)(((1L << bits) - 1) * Param(p,"DutyPercent",50) / 100);
                    if(peripherals.Where(x=>x.Kind=="LEDC"&&ConfigValidator.LedcTimer(x)==timer).First()==p)
                    {
                        Add($"ledc_timer_config_t {id}_timer = {{ .speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = (ledc_timer_bit_t){bits}, .timer_num = LEDC_TIMER_{timer}, .freq_hz = {Param(p,"FrequencyHz",1000)}, .clk_cfg = {ClockCatalog.Resolve(project,p,"LEDC_AUTO_CLK")} }};");
                        Add($"ESP_ERROR_CHECK(ledc_timer_config(&{id}_timer));");
                    }
                    string interruptType = profile.IsSixOrNewer ? "" : ".intr_type = LEDC_INTR_DISABLE, ";
                    Add($"ledc_channel_config_t {id}_channel = {{ .gpio_num = {Pin(p.Instance,"PWM")}, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = LEDC_CHANNEL_{index}, {interruptType}.timer_sel = LEDC_TIMER_{timer}, .duty = {duty}, .hpoint = 0 }};");
                    Add($"ESP_ERROR_CHECK(ledc_channel_config(&{id}_channel));");
                    break;
                case "GPTimer":
                    includes.Add("driver/gptimer.h");
                    int resolution = Param(p,"ResolutionHz",1000000);
                    long ticks = Math.Max(1, resolution * (long)Param(p,"PeriodUs",1000000) / 1000000);
                    declarations.AppendLine($"gptimer_handle_t mx_{id};");
                    Add($"gptimer_config_t {id}_cfg = {{ .clk_src = {ClockCatalog.Resolve(project,p,"GPTIMER_CLK_SRC_DEFAULT")}, .direction = GPTIMER_COUNT_UP, .resolution_hz = {resolution}, .intr_priority = {Param(p,"InterruptPriority",0)} }};");
                    Add($"ESP_ERROR_CHECK(gptimer_new_timer(&{id}_cfg, &mx_{id}));");
                    Add($"gptimer_alarm_config_t {id}_alarm = {{ .alarm_count = {ticks}ULL, .reload_count = 0, .flags.auto_reload_on_alarm = {Bool(Param(p,"AutoReload",1)==1)} }};");
                    Add($"ESP_ERROR_CHECK(gptimer_set_alarm_action(mx_{id}, &{id}_alarm));");
                    Add($"ESP_ERROR_CHECK(gptimer_enable(mx_{id}));");
                    Add($"ESP_ERROR_CHECK(gptimer_start(mx_{id}));");
                    break;
                case "ULP": UlpGenerator.Render(project,p,includes,declarations,Add);break;
                default:
                    AdvancedPeripheralGenerator.Render(project,p,index,profile,includes,declarations,Add);
                    break;
            }
        }
        foreach (var pin in project.Pins.Where(p => !p.Function.StartsWith("GPIO_") && !p.Function.StartsWith("ADC")))
        {
            if (pin.PullUp) Add($"ESP_ERROR_CHECK(gpio_pullup_en({pin.Pin}));");
            if (pin.PullDown) Add($"ESP_ERROR_CHECK(gpio_pulldown_en({pin.Pin}));");
        }
        if (project.EnableWifi)
        {
            includes.UnionWith(["esp_wifi.h","esp_event.h","esp_netif.h"]);
            SystemConfiguration.RenderWifi(project,Add);
        }
        if (project.EnableBluetooth)
            SystemConfiguration.RenderBluetooth(project,profile,includes,declarations,Add);
        SystemConfiguration.RenderRtos(project,includes,declarations,Add);
        int timingIndex=0;
        foreach (var task in project.Tasks)
        {
            if(task.PeriodMs>0)
            {
                includes.Add("esp32mx_timing.h");includes.Add("esp_timer.h");
                declarations.AppendLine(RtosTiming.RenderTask(task,timingIndex++));
            }
            else declarations.AppendLine($"__attribute__((weak)) void mx_task_{task.Name}(void *arg) {{ (void)arg; for (;;) vTaskDelay(pdMS_TO_TICKS(1000)); }}");
            Add($"ESP_ERROR_CHECK(xTaskCreatePinnedToCore(mx_task_{task.Name}, \"{task.Name}\", {task.StackSize}, NULL, {task.Priority}, NULL, {(task.Core < 0 ? "tskNO_AFFINITY" : task.Core.ToString())}) == pdPASS ? ESP_OK : ESP_FAIL);");
        }
        return string.Join('\n', includes.Select(header => "#include \"" + header + "\"")) + "\n\n/* USER CODE BEGIN Includes / 用户头文件 */\n/* USER CODE END Includes */\n\n" +
            declarations + "\n/* USER CODE BEGIN Declarations / 用户变量及函数 */\n/* USER CODE END Declarations */\n\nvoid esp32mx_init(void)\n{\n    /* USER CODE BEGIN BeforeInit */\n    /* USER CODE END BeforeInit */\n" + initialization + "    /* USER CODE BEGIN AfterInit */\n    /* USER CODE END AfterInit */\n}\n";
    }

    private static string Bool(bool value) => value ? "1" : "0";
}
