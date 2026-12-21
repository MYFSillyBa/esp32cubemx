using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ESP32CubeMX.Core;

public sealed record HardwareTestResult(string Name,string Kind,bool Passed,double ElapsedMs,string Detail);
public sealed record HardwareTestReport(string Target,string Project,string Port,DateTimeOffset CapturedAt,IReadOnlyList<HardwareTestResult> Tests,IReadOnlyList<TraceMeasurement> Timing)
{
    public bool Passed=>Tests.Count>0&&Tests.All(t=>t.Passed);
}
public interface IHardwareTestTransport:IDisposable
{
    string Description {get;}
    Task<string> ExchangeAsync(string request,string prefix,int timeoutMs,CancellationToken token);
}

public sealed class SerialHardwareTransport: IHardwareTestTransport
{
    private readonly SerialPort serial;
    public string Description=>serial.PortName;
    public SerialHardwareTransport(string port,int baud)
    {
        if(!SerialPort.GetPortNames().Contains(port,StringComparer.OrdinalIgnoreCase))throw new ArgumentException("请选择当前已连接的串口。");
        serial=new SerialPort(port,baud,Parity.None,8,StopBits.One){ReadTimeout=100,WriteTimeout=1000,NewLine="\n",DtrEnable=false,RtsEnable=false};
        serial.Open();
    }
    public async Task<string> ExchangeAsync(string request,string prefix,int timeoutMs,CancellationToken token)
    {
        return await Task.Run(()=>{
            token.ThrowIfCancellationRequested();
            serial.WriteLine(request);
            var elapsed=Stopwatch.StartNew();
            while(elapsed.ElapsedMilliseconds<timeoutMs)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string line=serial.ReadLine().Trim();
                    if(line.StartsWith(prefix,StringComparison.Ordinal))return line[prefix.Length..];
                }
                catch(TimeoutException){}
            }
            throw new TimeoutException("目标固件未在规定时间返回匹配的测试帧。");
        },token);
    }
    public void Dispose()=>serial.Dispose();
}

public static class HardwareVerification
{
    public static readonly string[] TestKinds=["Ping","GpioRead","GpioLoopback","AdcRange","ProtocolRecovery","I2cRecovery","Timing","ResetReason","RebootRecovery"];
    public static string Fingerprint(ProjectConfig project)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(project,ProjectStore.Json)))).ToLowerInvariant()[..16];

    public static IEnumerable<Diagnostic> Validate(ProjectConfig project)
    {
        var config=project.Verification;
        if(!config.EnableTargetAgent)yield break;
        var peripheral=ConfigValidator.EffectivePeripherals(project).FirstOrDefault(p=>p.Instance==config.TestUart&&p.Kind=="UART");
        bool tx=project.Pins.Any(p=>p.Function==config.TestUart+"_TX"),rx=project.Pins.Any(p=>p.Function==config.TestUart+"_RX");
        if(peripheral is null||!tx||!rx||ConfigValidator.Number(peripheral,"DmaMode",0)!=0||ConfigValidator.Number(peripheral,"Rs485",0)!=0||ConfigValidator.Number(peripheral,"Parity",0)!=0||ConfigValidator.Number(peripheral,"DataBits",8)!=8||ConfigValidator.Number(peripheral,"StopBits",1)!=1)
            yield return new("错误","在环测试需要已配置普通 UART 的 TX、RX，使用 8N1、无 DMA 和无 RS485 模式。","硬件在环");
        foreach(int pin in config.WritableTestPins.Distinct())
            if(!project.Pins.Any(p=>p.Pin==pin&&p.Function is "GPIO_Output" or "GPIO_InputOutput" or "GPIO_OpenDrain"))
                yield return new("错误",$"测试输出 GPIO{pin} 没有配置为可写 GPIO。","硬件在环");
        if(project.ApplicationActions.Any(a=>a.Kind=="UartEcho"&&project.BoardDevices.Any(d=>d.Name==a.Device&&d.BusInstance==config.TestUart)))
            yield return new("错误","业务 UART 回显与在环测试代理不能同时占用同一个串口。","硬件在环");
        foreach(var test in config.HardwareTests)
        {
            if(!TestKinds.Contains(test.Kind)||string.IsNullOrWhiteSpace(test.Name)||test.Iterations is <1 or >10000||test.TimeoutMs is <50 or >30000||test.Minimum>test.Maximum)
                yield return new("错误",$"测试 {test.Name} 的类型、重复次数、超时或范围无效。","硬件在环");
            if(test.Kind=="RebootRecovery"&&!config.AllowResetTest)yield return new("错误","复位恢复测试需要明确启用目标复位。","硬件在环");
            if(test.Kind=="I2cRecovery"&&(test.Value is <8 or >119||test.OutputPin is <8 or >119||test.OutputPin==test.Value||
                !ConfigValidator.EffectivePeripherals(project).Any(p=>p.Instance=="I2C"+test.Pin&&p.Kind=="I2C"&&ConfigValidator.Number(p,"Role",0)==0)))
                yield return new("错误",$"测试 {test.Name} 需要 I2C 主机号、实际从机地址及独立空闲地址（7 位十进制 8–119）。","硬件在环");
            if(test.Kind=="GpioLoopback"&&(!config.WritableTestPins.Contains(test.OutputPin)||test.OutputPin==test.Pin||!project.Pins.Any(p=>p.Pin==test.Pin&&p.Function is "GPIO_Input" or "GPIO_InputOutput" or "GPIO_Interrupt")))
                yield return new("错误",$"测试 {test.Name} 需要获准输出和独立输入引脚。","硬件在环");
            if(test.Kind=="GpioRead"&&!project.Pins.Any(p=>p.Pin==test.Pin&&p.Function is "GPIO_Input" or "GPIO_InputOutput" or "GPIO_Interrupt" or "GPIO_OpenDrain"))
                yield return new("错误",$"测试 {test.Name} 引用的 GPIO 未配置输入。","硬件在环");
            if(test.Kind=="AdcRange"&&!project.Pins.Any(p=>p.Pin==test.Pin&&p.Function.StartsWith("ADC")&&!ConfigValidator.EffectivePeripherals(project).Any(b=>b.Instance==p.Function.Split('_')[0]&&ConfigValidator.Number(b,"Continuous",0)==1)))
                yield return new("错误",$"测试 {test.Name} 需要一次性 ADC 采样引脚。","硬件在环");
        }
    }

    public static int BaudRate(ProjectConfig project)=>ConfigValidator.Number(ConfigValidator.EffectivePeripherals(project).Single(p=>p.Instance==project.Verification.TestUart),"BaudRate",115200);

    public static async Task<HardwareTestReport> RunAsync(ProjectConfig project,IHardwareTestTransport transport,Action<string>? progress=null,CancellationToken token=default)
    {
        if(!project.Verification.EnableTargetAgent)throw new InvalidOperationException("请先启用测试代理并编译烧录测试固件。");
        var errors=Validate(project).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
        async Task<string> Command(string command,int timeout,bool restore=false)
        {
            string id=Guid.NewGuid().ToString("N")[..12];
            return await transport.ExchangeAsync("MX "+id+" "+command,"MX "+id+" ",timeout,restore?CancellationToken.None:token);
        }
        string expected=$"OK {project.Target} {project.Name} {Fingerprint(project)}";
        string hello=await Command("HELLO",4000);
        if(hello!=expected)throw new IOException("目标身份或工程指纹不匹配，请确认烧录的是本次生成的测试固件。");
        var tests=project.Verification.HardwareTests.Count>0?project.Verification.HardwareTests:new List<HardwareTestCase>{new(){Name="连接检查",Kind="Ping",Iterations=5},new(){Name="协议错误恢复",Kind="ProtocolRecovery"}};
        var results=new List<HardwareTestResult>();var traces=new List<TraceMeasurement>();
        foreach(var test in tests)
        {
            token.ThrowIfCancellationRequested();progress?.Invoke("执行 "+test.Name);
            var elapsed=Stopwatch.StartNew();bool pass=true;string detail="";double maximumMs=0;
            try
            {
                for(int i=0;i<test.Iterations;i++)
                {
                    var start=Stopwatch.StartNew();string response;
                    switch(test.Kind)
                    {
                        case "Ping":
                            response=await Command("PING",test.TimeoutMs);pass=response=="OK PONG";detail=response;break;
                        case "ProtocolRecovery":
                            response=await Command("INVALID_COMMAND",test.TimeoutMs);
                            pass=response.StartsWith("ERR")&&await Command("PING",test.TimeoutMs)=="OK PONG";detail=response+"；后续 PING "+(pass?"通过":"失败");break;
                        case "I2cRecovery":
                            response=await Command($"I2C_PROBE {test.Pin} {test.Value}",test.TimeoutMs);
                            string nack=await Command($"I2C_PROBE {test.Pin} {test.OutputPin}",test.TimeoutMs);
                            string recovered=await Command($"I2C_PROBE {test.Pin} {test.Value}",test.TimeoutMs);
                            pass=response=="OK"&&nack=="ERR NACK"&&recovered=="OK";detail=$"正常地址 {response} · 空闲地址 {nack} · 再次访问 {recovered}";break;
                        case "GpioRead":
                            response=await Command($"READ {test.Pin}",test.TimeoutMs);pass=response==$"OK {test.Value}";detail=response;break;
                        case "GpioLoopback":
                            int initial=project.Pins.Single(p=>p.Pin==test.OutputPin).InitialHigh?1:0;
                            try
                            {
                                pass=await Command($"WRITE {test.OutputPin} 0",test.TimeoutMs)=="OK"&&await Command($"READ {test.Pin}",test.TimeoutMs)=="OK 0"&&
                                     await Command($"WRITE {test.OutputPin} 1",test.TimeoutMs)=="OK"&&await Command($"READ {test.Pin}",test.TimeoutMs)=="OK 1";
                                detail=pass?"低、高电平回环均正确。":"输入电平与输出不匹配。";
                            }
                            finally{try{if(await Command($"WRITE {test.OutputPin} {initial}",test.TimeoutMs,true)!="OK")throw new IOException("目标未确认电平恢复。");}catch(Exception ex){pass=false;detail+=" 恢复初始电平失败："+ex.Message;progress?.Invoke(detail);}}
                            break;
                        case "AdcRange":
                            response=await Command($"ADC {test.Pin}",test.TimeoutMs);
                            pass=response.StartsWith("OK ")&&int.TryParse(response[3..],out int sample)&&sample>=test.Minimum&&sample<=test.Maximum;detail=response;break;
                        case "ResetReason":
                            response=await Command("RESET_REASON",test.TimeoutMs);pass=response.StartsWith("OK ")&&(test.Value<0||response==$"OK {test.Value}");detail=response;break;
                        case "RebootRecovery":
                            response=await Command("REBOOT",test.TimeoutMs);if(response!="OK"){pass=false;detail=response;break;}
                            await Task.Delay(600,token);
                            pass=false;var recovery=Stopwatch.StartNew();
                            while(recovery.ElapsedMilliseconds<test.TimeoutMs)
                            {
                                try{if(await Command("HELLO",Math.Min(500,test.TimeoutMs))==expected){pass=true;break;}}catch(TimeoutException){}
                            }
                            detail=pass?$"身份恢复，恢复时间 {recovery.ElapsedMilliseconds+600} ms":"复位后超时";break;
                        case "Timing":
                            response=await Command("TIMING "+test.Value,test.TimeoutMs);
                            string[] parts=response.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                            pass=parts.Length==8&&parts[0]=="OK"&&parts.Skip(2).All(v=>long.TryParse(v,out var n)&&n>=0);
                            if(pass)
                            {
                                var t=new TraceMeasurement(parts[1],long.Parse(parts[2]),long.Parse(parts[3]),long.Parse(parts[4]),long.Parse(parts[5]),long.Parse(parts[6]),int.Parse(parts[7]));
                                traces.RemoveAll(x=>x.Task==t.Task);traces.Add(t);pass=t.Count>0&&t.DeadlineMisses==0&&(test.Maximum<=0||t.MaxResponseUs<=test.Maximum);
                            }
                            detail=response;break;
                        default:pass=false;detail="不支持的测试类型。";break;
                    }
                    maximumMs=Math.Max(maximumMs,start.Elapsed.TotalMilliseconds);
                    if(!pass)break;
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception ex){pass=false;detail=ex.Message;}
            results.Add(new(test.Name,test.Kind,pass,elapsed.Elapsed.TotalMilliseconds,$"{detail} · 单次最长 {maximumMs:0.###} ms"));
            progress?.Invoke((pass?"通过 ":"失败 ")+test.Name+" "+detail);
        }
        return new(project.Target,project.Name,transport.Description,DateTimeOffset.UtcNow,results,traces);
    }

    public static string RenderAgent(ProjectConfig project)
    {
        int port=int.Parse(project.Verification.TestUart[4..]);
        var code=new StringBuilder($"""
            #include "esp32mx.h"
            #include "esp_system.h"
            #include "driver/gpio.h"
            #include "driver/uart.h"
            #include "freertos/FreeRTOS.h"
            #include "freertos/task.h"
            #include <stdio.h>
            #include <string.h>
            #include <inttypes.h>
            #define TEST_UART UART_NUM_{port}
            """+"\n");
        bool timing=project.Tasks.Any(t=>t.PeriodMs>0);
        if(timing)code.AppendLine("#include \"esp32mx_timing.h\"");
        code.AppendLine("""
            static void reply(const char *id, const char *text)
            {
                char buffer[200];
                int n = snprintf(buffer, sizeof(buffer), "MX %s %s\n", id, text);
                if (n > 0 && n < sizeof(buffer)) uart_write_bytes(TEST_UART, buffer, n);
            }
            static bool allowed_read(int pin)
            {
                switch (pin) {
            """);
        foreach(var pin in project.Pins.Where(p=>p.Function is "GPIO_Input" or "GPIO_InputOutput" or "GPIO_Interrupt" or "GPIO_OpenDrain").Select(p=>p.Pin).Distinct())code.AppendLine($"    case {pin}: return true;");
        code.AppendLine("    default: return false;\n    }\n}\nstatic bool allowed_write(int pin)\n{\n    switch (pin) {");
        foreach(int pin in project.Verification.WritableTestPins.Distinct())code.AppendLine($"    case {pin}: return true;");
        code.AppendLine("    default: return false;\n    }\n}\nstatic esp_err_t adc_read(int pin, int *value)\n{\n    (void)value;\n    switch (pin) {");
        foreach(var pin in project.Pins.Where(p=>p.Function.StartsWith("ADC")&&!ConfigValidator.EffectivePeripherals(project).Any(b=>b.Instance==p.Function.Split('_')[0]&&ConfigValidator.Number(b,"Continuous",0)==1)))
            code.AppendLine($"    case {pin.Pin}: return adc_oneshot_read(mx_{pin.Function.Split('_')[0].ToLowerInvariant()}, ADC_CHANNEL_{pin.Function.Split("CH")[1]}, value);");
        code.AppendLine("    default: return ESP_ERR_INVALID_ARG;\n    }\n}");
        var i2cBuses=ConfigValidator.EffectivePeripherals(project).Where(p=>p.Kind=="I2C"&&ConfigValidator.Number(p,"Role",0)==0).ToArray();
        if(i2cBuses.Length>0)
        {
            code.AppendLine("static esp_err_t probe_i2c(int bus, int address)\n{\n    if (address < 8 || address > 119) return ESP_ERR_INVALID_ARG;\n    switch (bus) {");
            foreach(var bus in i2cBuses)code.AppendLine($"    case {bus.Instance[3..]}: return i2c_master_probe(mx_{bus.Instance.ToLowerInvariant()}, (uint16_t)address, 100);");
            code.AppendLine("    default: return ESP_ERR_INVALID_ARG;\n    }\n}");
        }
        code.AppendLine("""
            static void handle_line(const char *line)
            {
                char id[16], command[32], out[170];
                int pin = -1, value = -1;
                if (sscanf(line, "MX %15s %31s %d %d", id, command, &pin, &value) < 2) return;
            """);
        code.AppendLine($"    if (strcmp(command, \"HELLO\") == 0) {{ reply(id, \"OK {project.Target} {project.Name} {Fingerprint(project)}\"); return; }}");
        code.AppendLine("""
                if (strcmp(command, "PING") == 0) { reply(id, "OK PONG"); return; }
                if (strcmp(command, "READ") == 0 && allowed_read(pin)) {
                    snprintf(out, sizeof(out), "OK %d", gpio_get_level(pin)); reply(id, out); return;
                }
                if (strcmp(command, "WRITE") == 0 && allowed_write(pin) && (value == 0 || value == 1)) {
                    reply(id, gpio_set_level(pin, value) == ESP_OK ? "OK" : "ERR GPIO"); return;
                }
                if (strcmp(command, "ADC") == 0 && adc_read(pin, &value) == ESP_OK) {
                    snprintf(out, sizeof(out), "OK %d", value); reply(id, out); return;
                }
                if (strcmp(command, "RESET_REASON") == 0) {
                    snprintf(out, sizeof(out), "OK %d", (int)esp_reset_reason()); reply(id, out); return;
                }
            """);
        if(i2cBuses.Length>0)code.AppendLine("""
                if (strcmp(command, "I2C_PROBE") == 0) {
                    esp_err_t err = probe_i2c(pin, value);
                    reply(id, err == ESP_OK ? "OK" : err == ESP_ERR_NOT_FOUND ? "ERR NACK" : "ERR I2C");
                    return;
                }
            """);
        if(timing)code.AppendLine("""
                if (strcmp(command, "TIMING") == 0 && pin >= 0) {
                    mx_task_timing_t m;
                    if (esp32mx_timing_get((size_t)pin, &m)) {
                        snprintf(out, sizeof(out), "OK %s %" PRIu64 " %" PRId64 " %" PRId64 " %" PRId64 " %" PRIu64 " %" PRIu32,
                            esp32mx_timing_name((size_t)pin), m.count, m.max_execution_us, m.max_response_us, m.max_jitter_us, m.deadline_misses, m.stack_watermark);
                        reply(id, out); return;
                    }
                }
            """);
        if(project.Verification.AllowResetTest)code.AppendLine("    if (strcmp(command, \"REBOOT\") == 0) { reply(id, \"OK\"); uart_wait_tx_done(TEST_UART, pdMS_TO_TICKS(100)); esp_restart(); }");
        code.AppendLine("""
                reply(id, "ERR UNSUPPORTED");
            }
            static void test_worker(void *arg)
            {
                (void)arg;
                char line[180]; size_t used = 0; bool overflow = false;
                for (;;) {
                    uint8_t value;
                    if (uart_read_bytes(TEST_UART, &value, 1, pdMS_TO_TICKS(20)) != 1) continue;
                    if (value == '\n') { if (!overflow) { line[used] = 0; handle_line(line); } used = 0; overflow = false; }
                    else if (value != '\r' && !overflow) {
                        if (used < sizeof(line) - 1) line[used++] = (char)value;
                        else overflow = true;
                    }
                }
            }
            esp_err_t esp32mx_target_test_start(void)
            {
                return xTaskCreate(test_worker, "mx_test", 4096, NULL, 4, NULL) == pdPASS ? ESP_OK : ESP_ERR_NO_MEM;
            }
            """);
        return code.ToString();
    }
}

public sealed record PulseCaptureReport(string Sha256,int Periods,double AverageHz,double MinimumPeriodUs,double MaximumPeriodUs,double JitterUs,double? DutyPercent,bool Passed);
public sealed record FaultRecoveryReport(string Sha256,string Fault,int Trials,int Failed,double MaximumRecoveryMs,bool Passed);

public static class ReliabilityAnalysis
{
    public static PulseCaptureReport AnalyzePulseCsv(string path,double expectedHz,double tolerancePercent,double maximumJitterUs)
    {
        if(expectedHz<=0||tolerancePercent<0||maximumJitterUs<0)throw new ArgumentException("频率和容差无效。");
        var lines=File.ReadAllLines(path);
        if(lines.Length<4||!lines[0].Trim().Equals("TimestampUs,Level",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("输入 CSV 列应为 TimestampUs,Level。");
        var edges=lines.Skip(1).Where(l=>!string.IsNullOrWhiteSpace(l)).Select(l=>l.Split(',')).Select(f=>(Time:double.Parse(f[0],CultureInfo.InvariantCulture),Level:int.Parse(f[1],CultureInfo.InvariantCulture))).ToArray();
        if(edges.Any(e=>!double.IsFinite(e.Time)||e.Level is not (0 or 1))||edges.Zip(edges.Skip(1),(a,b)=>b.Time<=a.Time||a.Level==b.Level).Any(x=>x))
            throw new InvalidDataException("采样时间必须递增，电平边沿必须交替。");
        var rising=edges.Where(e=>e.Level==1).Select(e=>e.Time).ToArray();
        var periods=rising.Zip(rising.Skip(1),(a,b)=>b-a).ToArray();
        if(periods.Length<2)throw new InvalidDataException("至少需要两个完整周期。");
        double average=periods.Average(),hz=1e6/average,jitter=periods.Max()-periods.Min();
        var high=new List<double>();for(int i=0;i<edges.Length-1;i++)if(edges[i].Level==1&&edges[i].Time>=rising[0]&&edges[i+1].Time<=rising[^1])high.Add(edges[i+1].Time-edges[i].Time);
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        bool pass=Math.Abs(hz-expectedHz)/expectedHz*100<=tolerancePercent&&jitter<=maximumJitterUs;
        return new(hash,periods.Length,hz,periods.Min(),periods.Max(),jitter,high.Count==periods.Length?100*high.Sum()/periods.Sum():null,pass);
    }

    public static IReadOnlyList<FaultRecoveryReport> AnalyzeFaultCsv(string path,double maxRecoveryMs)
    {
        if(maxRecoveryMs<=0)throw new ArgumentException("恢复时间预算必须大于零。");
        var lines=File.ReadAllLines(path);
        if(lines.Length<2||!lines[0].Trim().Equals("Fault,InjectedUs,RecoveredUs,Success",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("输入 CSV 列应为 Fault,InjectedUs,RecoveredUs,Success。");
        var events=lines.Skip(1).Where(l=>!string.IsNullOrWhiteSpace(l)).Select(l=>l.Split(',')).Select(f=>(Fault:f[0],Start:double.Parse(f[1],CultureInfo.InvariantCulture),End:double.Parse(f[2],CultureInfo.InvariantCulture),Success:bool.Parse(f[3]))).ToArray();
        if(events.Length==0||events.Any(e=>!double.IsFinite(e.Start)||!double.IsFinite(e.End)||e.End<e.Start))throw new InvalidDataException("故障注入记录无效。");
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        return events.GroupBy(e=>e.Fault).Select(g=>new FaultRecoveryReport(hash,g.Key,g.Count(),g.Count(e=>!e.Success),g.Max(e=>(e.End-e.Start)/1000),g.All(e=>e.Success&&(e.End-e.Start)/1000<=maxRecoveryMs))).ToArray();
    }
}
