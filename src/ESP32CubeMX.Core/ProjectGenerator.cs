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
        // Any generated file edited by the user is preserved and requires explicit reconciliation.
        foreach (var (relative, contents) in files)
        {
            string path = Path.Combine(directory, relative);
            if (File.Exists(path) && (!previous.TryGetValue(relative, out string? known) || Hash(File.ReadAllText(path)) != known) && File.ReadAllText(path) != contents)
                throw new IOException($"文件已存在或被手动修改，已保留: {relative}");
        }
        foreach (var (relative, contents) in files)
        {
            string path = Path.Combine(directory, relative);
            if (!File.Exists(path) || File.ReadAllText(path) != contents) ProjectStore.WriteAtomically(path, contents);
        }
        foreach (var (relative, known) in previous.Where(pair => !files.ContainsKey(pair.Key)))
        {
            string path = Path.Combine(directory, relative);
            if (File.Exists(path) && Hash(File.ReadAllText(path)) == known) File.Delete(path);
        }
        var preserved = new Dictionary<string, string>
        {
            ["main/CMakeLists.txt"] = "idf_component_register(SRCS \"main.c\" INCLUDE_DIRS \".\" REQUIRES esp32mx_config)\n",
            ["main/main.c"] = "#include \"esp32mx.h\"\n\nvoid app_main(void)\n{\n    esp32mx_init();\n    // Add application logic here. This file is preserved on regeneration.\n}\n"
        };
        foreach (var (relative, contents) in preserved)
        {
            string path = Path.Combine(directory, relative);
            if (!File.Exists(path)) ProjectStore.WriteAtomically(path, contents);
        }
        // ESP-IDF defaults are re-evaluated by the next build using an app-owned config.
        // Delete only when our managed defaults changed, keeping external sdkconfig files untouched.
        string configFile = Path.Combine(directory, ".esp32mx", "sdkconfig");
        if (previous.TryGetValue("sdkconfig.defaults", out string? oldDefaults) && oldDefaults != Hash(files["sdkconfig.defaults"]) && File.Exists(configFile))
            File.Delete(configFile);
        ProjectStore.WriteAtomically(manifestPath, JsonSerializer.Serialize(files.ToDictionary(p => p.Key, p => Hash(p.Value)), ProjectStore.Json));
        ProjectStore.Save(project, projectPath);
    }

    private static string Hash(string contents) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)));

    public static Dictionary<string, string> Render(ProjectConfig project)
    {
        if (!IdfVersionSupport.TryResolve(project, out var profile, out string versionError))
            throw new InvalidOperationException(versionError);
        var peripherals = ConfigValidator.EffectivePeripherals(project);
        var dependencies = new HashSet<string> { "freertos", profile.UsesGranularDriverComponents ? "esp_driver_gpio" : "driver" };
        foreach (var item in peripherals)
        {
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
        if (project.Framework == ProjectFrameworks.PlatformIO && !ProjectFrameworks.SupportsPlatformIO(project.Target))
            throw new InvalidOperationException("PlatformIO 官方平台暂未提供当前芯片的开发板定义，请改用 ESP-IDF。");
        var files = new Dictionary<string,string>
        {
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
            ["components/esp32mx_config/include/esp32mx.h"] = RenderHeader(peripherals),
            ["sdkconfig.defaults"] = RenderDefaults(project, profile),
            ["components/esp32mx_config/esp32mx.c"] = RenderC(project, peripherals, profile)
        };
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
            if (project.Partitions.Count > 0) ini.Add("board_build.partitions = partitions.csv");
            files["platformio.ini"] = string.Join('\n', ini) + "\n";
        }
        if (project.Partitions.Count > 0)
            files["partitions.csv"] = "# Name, Type, SubType, Offset, Size, Flags\n" + string.Join('\n', ConfigValidator.LayoutPartitions(project).Select(p =>
                $"{p.Partition.Name},{p.Partition.Type},{p.Partition.Subtype},0x{p.Start:x},0x{p.Size:x},{p.Partition.Flags}")) + "\n";
        return files;
    }

    private static string RenderHeader(IReadOnlyList<PeripheralConfig> peripherals)
    {
        var includes = new SortedSet<string>();
        var declarations = new List<string>();
        foreach (var p in peripherals)
        {
            string id = p.Instance.ToLowerInvariant();
            switch (p.Kind)
            {
                case "I2C": includes.Add("driver/i2c_master.h"); declarations.Add($"extern i2c_master_bus_handle_t mx_{id};"); declarations.Add($"extern i2c_master_dev_handle_t mx_{id}_device;"); break;
                case "SPI": includes.Add("driver/spi_master.h"); declarations.Add($"extern spi_device_handle_t mx_{id};"); break;
                case "ADC": includes.Add("esp_adc/adc_oneshot.h"); declarations.Add($"extern adc_oneshot_unit_handle_t mx_{id};"); break;
                case "GPTimer": includes.Add("driver/gptimer.h"); declarations.Add($"extern gptimer_handle_t mx_{id};"); break;
            }
        }
        return "#pragma once\n" + string.Join('\n', includes.Select(h => "#include \"" + h + "\"")) +
            "\n#ifdef __cplusplus\nextern \"C\" {\n#endif\nvoid esp32mx_init(void);\nvoid esp32mx_gpio_interrupt(int gpio);\n" +
            string.Join('\n', declarations) + "\n#ifdef __cplusplus\n}\n#endif\n";
    }

    private static string RenderDefaults(ProjectConfig p, IdfVersionProfile profile)
    {
        var config = new Dictionary<string,string>(p.Kconfig)
        {
            [$"CONFIG_ESP_DEFAULT_CPU_FREQ_MHZ_{p.CpuFrequencyMHz}"] = "y",
            [$"CONFIG_ESPTOOLPY_FLASHSIZE_{p.FlashSizeMb}MB"] = "y"
        };
        if (p.Partitions.Count > 0)
        {
            config["CONFIG_PARTITION_TABLE_CUSTOM"] = "y";
            config["CONFIG_PARTITION_TABLE_CUSTOM_FILENAME"] = "\"partitions.csv\"";
        }
        if (p.EnableBluetooth)
        {
            config["CONFIG_BT_ENABLED"] = "y";
            config["CONFIG_BT_NIMBLE_ENABLED"] = "y";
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
        var gpio = project.Pins.Where(p => p.Function.StartsWith("GPIO_")).ToArray();
        if (gpio.Any(p => p.Function == "GPIO_Interrupt"))
        {
            declarations.AppendLine("__attribute__((weak)) void esp32mx_gpio_interrupt(int gpio) { (void)gpio; }");
            declarations.AppendLine("static void gpio_isr(void *arg) { esp32mx_gpio_interrupt((int)(intptr_t)arg); }");
            Add("ESP_ERROR_CHECK(gpio_install_isr_service(0));");
        }
        else declarations.AppendLine("__attribute__((weak)) void esp32mx_gpio_interrupt(int gpio) { (void)gpio; }");
        foreach (var pin in gpio)
        {
            string mode = pin.Function switch
            {
                "GPIO_Output" => "GPIO_MODE_OUTPUT", "GPIO_OpenDrain" => "GPIO_MODE_INPUT_OUTPUT_OD",
                "GPIO_InputOutput" => "GPIO_MODE_INPUT_OUTPUT", _ => "GPIO_MODE_INPUT"
            };
            string trigger = pin.Function == "GPIO_Interrupt" ? "GPIO_INTR_ANYEDGE" : "GPIO_INTR_DISABLE";
            if (mode != "GPIO_MODE_INPUT") Add($"ESP_ERROR_CHECK(gpio_set_level({pin.Pin}, 0));");
            Add($"gpio_config_t gpio_{pin.Pin} = {{ .pin_bit_mask = (1ULL << {pin.Pin}), .mode = {mode}, .pull_up_en = {Bool(pin.PullUp)}, .pull_down_en = {Bool(pin.PullDown)}, .intr_type = {trigger} }};");
            Add($"ESP_ERROR_CHECK(gpio_config(&gpio_{pin.Pin}));");
            if (pin.Function == "GPIO_Interrupt") Add($"ESP_ERROR_CHECK(gpio_isr_handler_add({pin.Pin}, gpio_isr, (void *)(intptr_t){pin.Pin}));");
        }
        foreach (var p in peripherals)
        {
            string id = p.Instance.ToLowerInvariant();
            int index = int.Parse(p.Instance[p.Kind.Length..]);
            switch (p.Kind)
            {
                case "UART":
                    includes.Add("driver/uart.h");
                    string parity = Param(p,"Parity",0) switch { 1 => "UART_PARITY_EVEN", 2 => "UART_PARITY_ODD", _ => "UART_PARITY_DISABLE" };
                    string flow = (Pin(p.Instance,"RTS")>=0,Pin(p.Instance,"CTS")>=0) switch { (true,true)=>"UART_HW_FLOWCTRL_CTS_RTS",(true,false)=>"UART_HW_FLOWCTRL_RTS",(false,true)=>"UART_HW_FLOWCTRL_CTS",_=>"UART_HW_FLOWCTRL_DISABLE" };
                    Add($"uart_config_t {id}_cfg = {{ .baud_rate = {Param(p,"BaudRate",115200)}, .data_bits = UART_DATA_{Param(p,"DataBits",8)}_BITS, .parity = {parity}, .stop_bits = UART_STOP_BITS_{Param(p,"StopBits",1)}, .flow_ctrl = {flow}, .rx_flow_ctrl_thresh = 64, .source_clk = UART_SCLK_DEFAULT }};");
                    Add($"ESP_ERROR_CHECK(uart_param_config(UART_NUM_{index}, &{id}_cfg));");
                    Add($"ESP_ERROR_CHECK(uart_set_pin(UART_NUM_{index}, {Pin(p.Instance,"TX")}, {Pin(p.Instance,"RX")}, {Pin(p.Instance,"RTS")}, {Pin(p.Instance,"CTS")}));");
                    Add($"ESP_ERROR_CHECK(uart_driver_install(UART_NUM_{index}, 1024, 0, 0, NULL, 0));");
                    break;
                case "I2C":
                    includes.Add("driver/i2c_master.h");
                    declarations.AppendLine($"i2c_master_bus_handle_t mx_{id};");
                    declarations.AppendLine($"i2c_master_dev_handle_t mx_{id}_device;");
                    Add($"i2c_master_bus_config_t {id}_cfg = {{ .i2c_port = {index}, .sda_io_num = {Pin(p.Instance,"SDA")}, .scl_io_num = {Pin(p.Instance,"SCL")}, .clk_source = I2C_CLK_SRC_DEFAULT, .glitch_ignore_cnt = 7, .flags.enable_internal_pullup = {Bool(project.Pins.Any(a => a.Function.StartsWith(p.Instance + "_") && a.PullUp))} }};");
                    Add($"ESP_ERROR_CHECK(i2c_new_master_bus(&{id}_cfg, &mx_{id}));");
                    Add($"i2c_device_config_t {id}_device = {{ .dev_addr_length = I2C_ADDR_BIT_LEN_7, .device_address = {Param(p,"DeviceAddress",80)}, .scl_speed_hz = {Param(p,"SpeedHz",100000)} }};");
                    Add($"ESP_ERROR_CHECK(i2c_master_bus_add_device(mx_{id}, &{id}_device, &mx_{id}_device));");
                    break;
                case "SPI":
                    includes.Add("driver/spi_master.h");
                    declarations.AppendLine($"spi_device_handle_t mx_{id};");
                    Add($"spi_bus_config_t {id}_cfg = {{ .mosi_io_num = {Pin(p.Instance,"MOSI")}, .miso_io_num = {Pin(p.Instance,"MISO")}, .sclk_io_num = {Pin(p.Instance,"SCLK")}, .quadwp_io_num = -1, .quadhd_io_num = -1, .max_transfer_sz = 4096 }};");
                    Add($"ESP_ERROR_CHECK(spi_bus_initialize(SPI{index}_HOST, &{id}_cfg, SPI_DMA_CH_AUTO));");
                    Add($"spi_device_interface_config_t {id}_dev = {{ .clock_speed_hz = {Param(p,"ClockHz",1000000)}, .mode = {Param(p,"Mode",0)}, .spics_io_num = {Pin(p.Instance,"CS")}, .queue_size = 4 }};");
                    Add($"ESP_ERROR_CHECK(spi_bus_add_device(SPI{index}_HOST, &{id}_dev, &mx_{id}));");
                    break;
                case "ADC":
                    includes.Add("esp_adc/adc_oneshot.h");
                    declarations.AppendLine($"adc_oneshot_unit_handle_t mx_{id};");
                    Add($"adc_oneshot_unit_init_cfg_t {id}_cfg = {{ .unit_id = ADC_UNIT_{index} }};");
                    Add($"ESP_ERROR_CHECK(adc_oneshot_new_unit(&{id}_cfg, &mx_{id}));");
                    Add($"adc_oneshot_chan_cfg_t {id}_channel = {{ .atten = ADC_ATTEN_DB_12, .bitwidth = ADC_BITWIDTH_DEFAULT }};");
                    foreach (var pin in project.Pins.Where(a => a.Function.StartsWith(p.Instance + "_CH")))
                        Add($"ESP_ERROR_CHECK(adc_oneshot_config_channel(mx_{id}, ADC_CHANNEL_{pin.Function.Split("CH")[1]}, &{id}_channel));");
                    break;
                case "LEDC":
                    includes.Add("driver/ledc.h");
                    int bits = Param(p,"ResolutionBits",10), timer = index / 2;
                    int duty = (int)(((1L << bits) - 1) * Param(p,"DutyPercent",50) / 100);
                    Add($"ledc_timer_config_t {id}_timer = {{ .speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = (ledc_timer_bit_t){bits}, .timer_num = LEDC_TIMER_{timer}, .freq_hz = {Param(p,"FrequencyHz",1000)}, .clk_cfg = LEDC_AUTO_CLK }};");
                    Add($"ESP_ERROR_CHECK(ledc_timer_config(&{id}_timer));");
                    string interruptType = profile.IsSixOrNewer ? "" : ".intr_type = LEDC_INTR_DISABLE, ";
                    Add($"ledc_channel_config_t {id}_channel = {{ .gpio_num = {Pin(p.Instance,"PWM")}, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = LEDC_CHANNEL_{index}, {interruptType}.timer_sel = LEDC_TIMER_{timer}, .duty = {duty}, .hpoint = 0 }};");
                    Add($"ESP_ERROR_CHECK(ledc_channel_config(&{id}_channel));");
                    break;
                case "GPTimer":
                    includes.Add("driver/gptimer.h");
                    int resolution = Param(p,"ResolutionHz",1000000);
                    long ticks = Math.Max(1, resolution * (long)Param(p,"PeriodUs",1000000) / 1000000);
                    declarations.AppendLine($"gptimer_handle_t mx_{id};");
                    Add($"gptimer_config_t {id}_cfg = {{ .clk_src = GPTIMER_CLK_SRC_DEFAULT, .direction = GPTIMER_COUNT_UP, .resolution_hz = {resolution} }};");
                    Add($"ESP_ERROR_CHECK(gptimer_new_timer(&{id}_cfg, &mx_{id}));");
                    Add($"gptimer_alarm_config_t {id}_alarm = {{ .alarm_count = {ticks}ULL, .reload_count = 0, .flags.auto_reload_on_alarm = true }};");
                    Add($"ESP_ERROR_CHECK(gptimer_set_alarm_action(mx_{id}, &{id}_alarm));");
                    Add($"ESP_ERROR_CHECK(gptimer_enable(mx_{id}));");
                    Add($"ESP_ERROR_CHECK(gptimer_start(mx_{id}));");
                    break;
            }
        }
        foreach (var pin in project.Pins.Where(p => !p.Function.StartsWith("GPIO_") && !p.Function.StartsWith("ADC")))
        {
            if (pin.PullUp) Add($"ESP_ERROR_CHECK(gpio_pullup_en({pin.Pin}));");
            if (pin.PullDown) Add($"ESP_ERROR_CHECK(gpio_pulldown_en({pin.Pin}));");
        }
        if (project.EnableWifi || project.EnableBluetooth)
        {
            includes.Add("nvs_flash.h");
            Add("ESP_ERROR_CHECK(nvs_flash_init());");
        }
        if (project.EnableWifi)
        {
            includes.UnionWith(["esp_wifi.h","esp_event.h","esp_netif.h"]);
            Add("ESP_ERROR_CHECK(esp_netif_init());");
            Add("ESP_ERROR_CHECK(esp_event_loop_create_default());");
            Add("esp_netif_create_default_wifi_sta();");
            Add("wifi_init_config_t wifi_config = WIFI_INIT_CONFIG_DEFAULT();");
            Add("ESP_ERROR_CHECK(esp_wifi_init(&wifi_config));");
            Add("ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));");
            Add("ESP_ERROR_CHECK(esp_wifi_start());");
        }
        if (project.EnableBluetooth)
        {
            includes.Add("nimble/nimble_port.h");
            includes.Add("nimble/nimble_port_freertos.h");
            declarations.AppendLine("static void mx_ble_host(void *arg) { (void)arg; nimble_port_run(); nimble_port_freertos_deinit(); }");
            Add("ESP_ERROR_CHECK(nimble_port_init());");
            Add("nimble_port_freertos_init(mx_ble_host);");
        }
        foreach (var task in project.Tasks)
        {
            declarations.AppendLine($"__attribute__((weak)) void mx_task_{task.Name}(void *arg) {{ (void)arg; for (;;) vTaskDelay(pdMS_TO_TICKS(1000)); }}");
            Add($"ESP_ERROR_CHECK(xTaskCreatePinnedToCore(mx_task_{task.Name}, \"{task.Name}\", {task.StackSize}, NULL, {task.Priority}, NULL, {(task.Core < 0 ? "tskNO_AFFINITY" : task.Core.ToString())}) == pdPASS ? ESP_OK : ESP_FAIL);");
        }
        return "/* Generated by ESP32CubeMX. Application logic belongs in main/main.c. */\n" +
            string.Join('\n', includes.Select(header => "#include \"" + header + "\"")) + "\n\n" +
            declarations + "\nvoid esp32mx_init(void)\n{\n" + initialization + "}\n";
    }

    private static string Bool(bool value) => value ? "1" : "0";
}
