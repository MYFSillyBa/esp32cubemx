using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static class BoardSupport
{
    public static readonly string[] DeviceKinds=["LED","Button","Mux4051","Analog","I2CRegister","SPI","UART"];
    public static readonly string[] ActionKinds=["Blink","ButtonToLed","ReadAnalog","MuxScan","I2CRead","UartEcho"];
    private static bool NameValid(string name)=>Regex.IsMatch(name,@"^[A-Za-z_][A-Za-z0-9_]{0,30}$");
    private static bool IsGpioOutput(string function)=>function is "GPIO_Output" or "GPIO_OpenDrain" or "GPIO_InputOutput";
    private static bool IsGpioInput(string function)=>function is "GPIO_Input" or "GPIO_Interrupt" or "GPIO_InputOutput" or "GPIO_OpenDrain";

    public static IReadOnlyList<BoardDeviceConfig> Infer(ProjectConfig project,SchematicSnapshot? schematic=null)
    {
        var result=new List<BoardDeviceConfig>();
        var baseline=project.SchematicSync?.Baseline??[];
        string Evidence(PinAssignment pin)=>baseline.FirstOrDefault(p=>p.IsPin&&p.Pin==pin.Pin)?.Evidence??pin.Label;
        string Detail(PinAssignment pin)=>baseline.FirstOrDefault(p=>p.IsPin&&p.Pin==pin.Pin)?.Detail??"";
        string Unique(string name,int gpio)
        {
            name=Regex.Replace(name,"[^A-Za-z0-9_]","_").Trim('_');
            if(name.Length==0||!char.IsAsciiLetter(name[0]))name="gpio"+gpio;
            name=name[..Math.Min(24,name.Length)];
            if(result.Any(d=>d.Name==name))name+="_"+gpio;
            return name;
        }
        foreach(var pin in project.Pins.OrderBy(p=>p.Pin))
        {
            string evidence=Evidence(pin);string label=pin.Label;
            if(IsGpioOutput(pin.Function)&&Regex.IsMatch(label+" "+evidence,@"\bLED\d*\b|指示灯",RegexOptions.IgnoreCase))
            {
                string name=Regex.Match(evidence,@"\bLED\d+\b",RegexOptions.IgnoreCase).Value;
                result.Add(new(){Kind="LED",Name=Unique(name.Length>0?name:label,pin.Pin),Pins=new(){["Signal"]=pin.Pin},ActiveLow=pin.InitialHigh,Model="LED",Evidence=evidence});
            }
            else if(IsGpioInput(pin.Function)&&Regex.IsMatch(label,@"(?:KEY|BTN|BUTTON)\d*|^BOOT$",RegexOptions.IgnoreCase))
            {
                result.Add(new(){Kind="Button",Name=Unique(label,pin.Pin),Pins=new(){["Signal"]=pin.Pin},ActiveLow=pin.PullUp||!pin.PullDown,Model="Button",Evidence=evidence});
            }
            else if(Regex.IsMatch(pin.Function,@"^ADC\d+_CH\d+$")&&!ConfigValidator.EffectivePeripherals(project).Any(p=>p.Instance==pin.Function.Split('_')[0]&&ConfigValidator.Number(p,"Continuous",0)==1))
                result.Add(new(){Kind="Analog",Name=Unique(label.Length>0?label:"adc"+pin.Pin,pin.Pin),Pins=new(){["Signal"]=pin.Pin},Evidence=evidence,BusInstance=pin.Function.Split('_')[0]});
        }
        var muxSignals=project.Pins.Select(p=>(Pin:p,Evidence:Evidence(p),Detail:Detail(p))).Where(p=>p.Evidence.Contains("4051",StringComparison.OrdinalIgnoreCase)||p.Detail.Contains("多路开关")).ToArray();
        var muxGroups=muxSignals.GroupBy(x=>Regex.Matches(x.Evidence,@"\b([A-Za-z]+\d+)\.(?:S[012]|E|Z|COM)\b",RegexOptions.IgnoreCase).Select(m=>m.Groups[1].Value).LastOrDefault()??"");
        foreach(var mux in muxGroups.Where(g=>g.Key.Length>0))
        {
            var roles=new Dictionary<string,int>();
            foreach(var item in mux)
            {
                var match=Regex.Match(item.Evidence,$@"\b{Regex.Escape(mux.Key)}\.(S[012]|E|Z|COM)\b",RegexOptions.IgnoreCase);
                if(match.Success)roles[match.Groups[1].Value.ToUpperInvariant() switch{"E"=>"Enable","Z" or "COM"=>"Common",var s=>s}]=item.Pin.Pin;
            }
            if(new[]{"S0","S1","S2"}.All(roles.ContainsKey))
                result.Add(new(){Name=Unique("mux_"+mux.Key,roles["S0"]),Kind="Mux4051",Reference=mux.Key,Model="74HC4051",Pins=roles,Evidence=string.Join("；",mux.Select(m=>m.Evidence))});
        }
        foreach(var peripheral in ConfigValidator.EffectivePeripherals(project))
        {
            string kind=peripheral.Kind switch{"I2C" when ConfigValidator.Number(peripheral,"Role",0)==0=>"I2CRegister","SPI" when ConfigValidator.Number(peripheral,"Role",0)==0=>"SPI","UART" when ConfigValidator.Number(peripheral,"DmaMode",0)==0=>"UART",_=>""};
            if(kind.Length==0)continue;
            var devices=new[]{""}.Concat(peripheral.Devices.Select(d=>d.Name));
            foreach(string device in devices)
                result.Add(new(){Kind=kind,Name=Unique(peripheral.Instance.ToLowerInvariant()+(device.Length>0?"_"+device:""),0),BusInstance=peripheral.Instance,BusDevice=device,Evidence="工程已配置 "+peripheral.Instance+(device.Length>0?" / "+device:"")});
        }
        foreach(var device in result)device.AutoDiscovered=true;
        return result;
    }

    public static IEnumerable<Diagnostic> Validate(ProjectConfig project)
    {
        var peripherals=ConfigValidator.EffectivePeripherals(project);
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var device in project.BoardDevices)
        {
            Diagnostic Error(string reason)=>new("错误",$"板级器件 {device.Name}：{reason}","BSP / 驱动");
            if(!NameValid(device.Name)||!names.Add(device.Name)){yield return Error("名称无效或重复。");continue;}
            if(!DeviceKinds.Contains(device.Kind)){yield return Error("未知板级驱动类型。");continue;}
            if(device.Pins.Values.Any(n=>project.Pins.All(p=>p.Pin!=n))){yield return Error("引用了没有配置的 GPIO。");continue;}
            string Function(string role)=>device.Pins.TryGetValue(role,out int gpio)?project.Pins.FirstOrDefault(p=>p.Pin==gpio)?.Function??"":"";
            if(device.Kind=="LED"&&!IsGpioOutput(Function("Signal")))yield return Error("LED 需要输出 GPIO。");
            if(device.Kind=="Button"&&!IsGpioInput(Function("Signal")))yield return Error("按键需要输入 GPIO。");
            if(device.Kind=="Analog"&&(!Regex.IsMatch(Function("Signal"),@"^ADC\d+_CH\d+$")||peripherals.Any(p=>p.Instance==Function("Signal").Split('_')[0]&&ConfigValidator.Number(p,"Continuous",0)==1)))yield return Error("模拟量驱动需要单次采样 ADC 通道。");
            if(device.Kind=="Mux4051")
            {
                if(new[]{"S0","S1","S2"}.Any(role=>!IsGpioOutput(Function(role)))||device.Pins.ContainsKey("Enable")&&!IsGpioOutput(Function("Enable")))
                    yield return Error("多路选择器需配置 S0、S1、S2 和可选 Enable 输出。");
                if(device.Pins.ContainsKey("Common")&&!IsGpioInput(Function("Common"))&&(!Regex.IsMatch(Function("Common"),@"^ADC\d+_CH\d+$")||peripherals.Any(p=>p.Instance==Function("Common").Split('_')[0]&&ConfigValidator.Number(p,"Continuous",0)==1)))
                    yield return Error("公共端须使用输入 GPIO 或单次 ADC。");
            }
            if(device.Kind is "I2CRegister" or "SPI" or "UART")
            {
                string kind=device.Kind=="I2CRegister"?"I2C":device.Kind;
                var bus=peripherals.FirstOrDefault(p=>p.Instance==device.BusInstance&&p.Kind==kind);
                if(bus is null||(kind=="UART"?ConfigValidator.Number(bus,"DmaMode",0)!=0:ConfigValidator.Number(bus,"Role",0)!=0))yield return Error("总线实例未启用或驱动模式不匹配。");
                else if(device.BusDevice.Length>0&&!bus.Devices.Any(d=>d.Name==device.BusDevice))yield return Error("总线设备不存在。");
            }
        }
        var actions=new HashSet<string>(StringComparer.Ordinal);
        foreach(var action in project.ApplicationActions)
        {
            Diagnostic Error(string reason)=>new("错误",$"业务动作 {action.Name}：{reason}","业务固件");
            if(!NameValid(action.Name)||!actions.Add(action.Name)||!ActionKinds.Contains(action.Kind)||action.PeriodMs is <1 or >3600000){yield return Error("名称、类型或执行周期无效。");continue;}
            var device=project.BoardDevices.FirstOrDefault(d=>d.Name==action.Device);
            string expected=action.Kind switch{"Blink"=>"LED","ButtonToLed"=>"Button","ReadAnalog"=>"Analog","MuxScan"=>"Mux4051","I2CRead"=>"I2CRegister","UartEcho"=>"UART",_=>""};
            if(device?.Kind!=expected)yield return Error($"需要已配置的 {expected} 驱动。");
            if(action.Kind=="ButtonToLed"&&!project.BoardDevices.Any(d=>d.Name==action.OutputDevice&&d.Kind=="LED"))yield return Error("需要 LED 输出设备。");
            if(action.Kind=="MuxScan"&&action.Value is <1 or >8)yield return Error("扫描通道数量应为 1–8。");
            if(action.Kind=="I2CRead"&&action.Register is <0 or >255)yield return Error("寄存器地址应为 0–255。");
        }
    }

    public static (string Header,string Source) Render(ProjectConfig project)
    {
        var header=new StringBuilder("#pragma once\n#include \"esp_err.h\"\n#include <stdint.h>\n#include <stdbool.h>\n#include <stddef.h>\n\n#ifdef __cplusplus\nextern \"C\" {\n#endif\n");
        var code=new StringBuilder("#include \"esp32mx_board.h\"\n#include \"esp32mx.h\"\n#include \"driver/gpio.h\"\n#include \"freertos/FreeRTOS.h\"\n#include \"freertos/task.h\"\n\n");
        void Function(string signature,string body){header.AppendLine(signature+";");code.AppendLine(signature+"\n{\n"+body+"\n}\n");}
        PinAssignment Pin(BoardDeviceConfig d,string role)=>project.Pins.Single(p=>p.Pin==d.Pins[role]);
        string Handle(BoardDeviceConfig d)=>"mx_"+d.BusInstance.ToLowerInvariant()+(d.BusDevice.Length>0?"_dev_"+d.BusDevice:d.Kind=="I2CRegister"?"_device":"");
        foreach(var device in project.BoardDevices)
        {
            string name="board_"+device.Name;
            switch(device.Kind)
            {
                case "LED":
                    Function($"esp_err_t {name}_set(bool on)",$"    return gpio_set_level({Pin(device,"Signal").Pin}, {(device.ActiveLow?"!on":"on")});");
                    break;
                case "Button":
                    Function($"bool {name}_pressed(void)",$"    return gpio_get_level({Pin(device,"Signal").Pin}) == {(device.ActiveLow?0:1)};");
                    break;
                case "Analog":
                    var adc=Pin(device,"Signal").Function.Split("_CH");
                    Function($"esp_err_t {name}_read(int *raw)",$"    if (raw == NULL) return ESP_ERR_INVALID_ARG;\n    return adc_oneshot_read(mx_{adc[0].ToLowerInvariant()}, ADC_CHANNEL_{adc[1]}, raw);");
                    break;
                case "Mux4051":
                    string enable=device.Pins.TryGetValue("Enable",out int en)?$"    ESP_RETURN_ON_ERROR(gpio_set_level({en}, 1), \"board\", \"mux disable\");\n":"";
                    string on=device.Pins.TryGetValue("Enable",out en)?$"    ESP_RETURN_ON_ERROR(gpio_set_level({en}, 0), \"board\", \"mux enable\");\n":"";
                    string select=$"    if (channel > 7) return ESP_ERR_INVALID_ARG;\n{enable}";
                    for(int bit=0;bit<3;bit++)select+=$"    ESP_RETURN_ON_ERROR(gpio_set_level({device.Pins["S"+bit]}, (channel >> {bit}) & 1), \"board\", \"select channel\");\n";
                    Function($"esp_err_t {name}_select(uint8_t channel)",select+on+"    return ESP_OK;");
                    if(device.Pins.TryGetValue("Common",out int common))
                    {
                        var assignment=project.Pins.Single(p=>p.Pin==common);
                        string read=assignment.Function.StartsWith("ADC")?$"return adc_oneshot_read(mx_{assignment.Function.Split('_')[0].ToLowerInvariant()}, ADC_CHANNEL_{assignment.Function.Split("CH")[1]}, value);":$"*value = gpio_get_level({common}); return ESP_OK;";
                        Function($"esp_err_t {name}_read(int *value)","    if (value == NULL) return ESP_ERR_INVALID_ARG;\n    "+read);
                    }
                    break;
                case "I2CRegister":
                    Function($"esp_err_t {name}_read(uint8_t reg, uint8_t *data, size_t length)",$"    if (data == NULL || length == 0) return ESP_ERR_INVALID_ARG;\n    return i2c_master_transmit_receive({Handle(device)}, &reg, 1, data, length, 1000);");
                    Function($"esp_err_t {name}_write(uint8_t reg, uint8_t value)",$"    uint8_t data[] = {{reg, value}};\n    return i2c_master_transmit({Handle(device)}, data, sizeof(data), 1000);");
                    break;
                case "SPI":
                    Function($"esp_err_t {name}_transfer(const uint8_t *tx, uint8_t *rx, size_t length)",$"    if (length == 0 || (tx == NULL && rx == NULL)) return ESP_ERR_INVALID_ARG;\n    spi_transaction_t t = {{.length = length * 8, .tx_buffer = tx, .rx_buffer = rx}};\n    return spi_device_transmit({Handle(device)}, &t);");
                    break;
                case "UART":
                    int port=int.Parse(device.BusInstance[4..]);
                    Function($"int {name}_read(uint8_t *data, size_t length, uint32_t timeout_ms)",$"    return uart_read_bytes(UART_NUM_{port}, data, length, pdMS_TO_TICKS(timeout_ms));");
                    Function($"int {name}_write(const uint8_t *data, size_t length)",$"    return uart_write_bytes(UART_NUM_{port}, data, length);");
                    break;
            }
        }
        header.AppendLine("/* USER CODE BEGIN PublicDeclarations */\n/* USER CODE END PublicDeclarations */\n#ifdef __cplusplus\n}\n#endif");
        if(project.BoardDevices.Any(d=>d.Kind=="Mux4051"))code.Insert(0,"#include \"esp_check.h\"\n");
        if(project.BoardDevices.Any(d=>d.Kind=="UART"))code.Insert(0,"#include \"driver/uart.h\"\n");
        code.AppendLine("/* USER CODE BEGIN BoardExtensions */\n/* USER CODE END BoardExtensions */");
        return (header.ToString(),code.ToString());
    }

    public static string RenderApplication(ProjectConfig project)
    {
        var code=new StringBuilder("#include \"esp32mx_board.h\"\n#include \"esp_log.h\"\n#include \"esp_timer.h\"\n#include \"freertos/FreeRTOS.h\"\n#include \"freertos/task.h\"\n\n");
        code.AppendLine("/* USER CODE BEGIN Includes */\n/* USER CODE END Includes */\nstatic const char *TAG = \"mx_app\";");
        foreach(var action in project.ApplicationActions)
        {
            string d="board_"+action.Device,n="app_"+action.Name;
            code.AppendLine($"static void {n}_step(void)\n{{");
            switch(action.Kind)
            {
                case "Blink":code.AppendLine($"    static bool on = false; on = !on; (void){d}_set(on);");break;
                case "ButtonToLed":code.AppendLine($"    (void)board_{action.OutputDevice}_set({d}_pressed());");break;
                case "ReadAnalog":code.AppendLine($"    int value = 0; if ({d}_read(&value) == ESP_OK) ESP_LOGI(TAG, \"{action.Name}=%d\", value);");break;
                case "MuxScan":
                    code.AppendLine($"    static uint8_t channel = 0; if ({d}_select(channel) == ESP_OK) {{");
                    if(project.BoardDevices.Single(x=>x.Name==action.Device).Pins.ContainsKey("Common"))code.AppendLine($"        int value = 0; if ({d}_read(&value) == ESP_OK) ESP_LOGI(TAG, \"{action.Name} %u=%d\", channel, value);");
                    code.AppendLine($"        channel = (channel + 1) % {action.Value};\n    }}");break;
                case "I2CRead":code.AppendLine($"    uint8_t value = 0; if ({d}_read({action.Register}, &value, 1) == ESP_OK) ESP_LOGI(TAG, \"{action.Name}=0x%02x\", value);");break;
                case "UartEcho":code.AppendLine($"    uint8_t data[64]; int n = {d}_read(data, sizeof(data), 0); if (n > 0) (void){d}_write(data, (size_t)n);");break;
            }
            code.AppendLine("}");
        }
        code.AppendLine("static void app_worker(void *arg)\n{\n    (void)arg;");
        foreach(var action in project.ApplicationActions)code.AppendLine($"    int64_t next_{action.Name} = 0;");
        code.AppendLine("    for (;;) {\n        int64_t now = esp_timer_get_time();");
        foreach(var action in project.ApplicationActions)code.AppendLine($"        if (now >= next_{action.Name}) {{ app_{action.Name}_step(); next_{action.Name} = now + INT64_C({(long)action.PeriodMs*1000}); }}");
        code.AppendLine("        /* USER CODE BEGIN ApplicationLoop */\n        /* USER CODE END ApplicationLoop */\n        vTaskDelay(1);\n    }\n}\n\nesp_err_t esp32mx_application_start(void)\n{\n    return xTaskCreate(app_worker, \"mx_app\", 4096, NULL, 5, NULL) == pdPASS ? ESP_OK : ESP_ERR_NO_MEM;\n}\n");
        return code.ToString();
    }
}
