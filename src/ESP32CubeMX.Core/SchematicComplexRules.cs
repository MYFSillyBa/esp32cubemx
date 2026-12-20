using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static partial class SchematicRecognizer
{
    private static void RecognizeRs485(SchematicSnapshot snapshot,Dictionary<int,ConnectedPin> connected,
        Dictionary<string,List<(SchematicComponent Component,SchematicPin Pin)>> nets,Dictionary<int,SchematicProposal> pins,
        List<SchematicProposal> proposals,ChipDefinition chip,string target,HashSet<string> used,List<string> warnings,
        Action<string,string,string,string,string,SchematicConfidence> addPeripheral,
        Func<ConnectedPin,string,SchematicConfidence,string,string,bool,bool,bool> addPin)
    {
        foreach(var component in snapshot.Components.Where(c=>Regex.IsMatch(ComponentText(c),
            @"MAX(?:348[3-9]|485|487)|SP(?:348[1-9]|485)|SN65HVD(?:0[6789]|1[0-9]{1,2}|3[0-9]{2})|SN75176|ADM(?:485|348[1-9])|RS[\s-]?485",RegexOptions.IgnoreCase)))
        {
            var endpoints=connected.Values.Where(p=>!pins.ContainsKey(p.Gpio)).SelectMany(p=>Trace(p.Net,nets)
                .Where(e=>e.Component.Reference==component.Reference).Select(e=>(Pin:p,Endpoint:e))).ToArray();
            ConnectedPin? Get(params string[] roles)
            {
                var matches=endpoints.Where(e=>roles.Contains(Normalize(e.Endpoint.Pin.Name))).Select(e=>e.Pin).DistinctBy(p=>p.Gpio).ToArray();
                return matches.Length==1?matches[0]:null;
            }
            var tx=Get("DI","D","TXD");var rx=Get("RO","R","RXD");
            if(tx is null||rx is null||tx.Gpio==rx.Gpio)continue;
            // A single direction line may drive DE and active-low RE. A fixed low RE is also valid.
            var de=Get("DE","DRIVERENABLE");var re=Get("RE","RECEIVERENABLE");
            bool receiverAlwaysOn=component.Pins.Any(p=>(Normalize(p.Name) is "RE" or "RECEIVERENABLE")&&p.Net is not null&&IsGroundNet(p.Net));
            string evidence=$"{component.Reference} RS-485 收发器：{tx.Net} → DI，{rx.Net} ← RO";
            if(!TryAddUart(tx,rx,null,SchematicConfidence.Confirmed,evidence,warnings,pins,chip,target,used,addPeripheral,addPin))continue;
            string instance=pins[tx.Gpio].Function.Split('_')[0];
            var peripheral=proposals.First(p=>p.IsPeripheral&&p.Instance==instance);
            if(de is not null&&de.Gpio!=tx.Gpio&&de.Gpio!=rx.Gpio&&(re?.Gpio==de.Gpio||receiverAlwaysOn)&&de.Definition.Functions.Contains(instance+"_RTS"))
            {
                if(addPin(de,instance+"_RTS",SchematicConfidence.Confirmed,$"{component.Reference}.DE 及接收使能连接 {de.Net}","RS-485 半双工方向控制，由 UART RTS 管理。",false,false))
                {peripheral.Parameters["Rs485"]="1";peripheral.Detail+=" 已识别半双工方向控制。";}
            }
            else
            {
                if(de is not null&&!pins.ContainsKey(de.Gpio))addPin(de,"GPIO_Output",SchematicConfidence.Confirmed,$"{component.Reference}.DE 与 {de.Net} 相连","发送驱动使能，初始化为禁用（低电平）。",false,false);
                if(re is not null&&!pins.ContainsKey(re.Gpio))addPin(re,"GPIO_Output",SchematicConfidence.Confirmed,$"{component.Reference}.~RE 与 {re.Net} 相连","接收使能输入，默认低电平。",false,false);
            }
        }
    }

    private static void RecognizeControlSignals(string target,Dictionary<int,ConnectedPin> connected,
        Dictionary<string,List<(SchematicComponent Component,SchematicPin Pin)>> nets,Dictionary<int,SchematicProposal> pins,List<SchematicProposal> proposals,
        HashSet<string> used,Action<string,string,string,string,string,SchematicConfidence> addPeripheral,
        Func<ConnectedPin,string,SchematicConfidence,string,string,bool,bool,bool> addPin)
    {
        foreach(var cp in connected.Values.Where(p=>!pins.ContainsKey(p.Gpio)))
        {
            var endpoints=Trace(cp.Net,nets).ToArray();
            var analog=endpoints.FirstOrDefault(e=>Regex.IsMatch(ComponentText(e.Component),@"NTC|THERMISTOR|热敏电阻|光敏电阻|LDR\b|POTENTIOMETER|电位器",RegexOptions.IgnoreCase)&&
                (Regex.IsMatch(Normalize(e.Pin.Name),@"^(?:W|WIPER|2)$")||e.Component.Pins.Count==2));
            string? adc=cp.Definition.Functions.FirstOrDefault(f=>f.StartsWith("ADC",StringComparison.Ordinal));
            var external=ExternalPull(cp,nets);
            if(analog is not null&&adc is not null&&(external.Up||external.Down||analog.Component.Pins.Count>=3))
            {
                string instance=adc.Split('_')[0];
                if(PeripheralCatalog.IsAvailable(target,"ADC",instance))
                {
                    string evidence=$"{analog.Path}（{analog.Component.Name}），GPIO{cp.Gpio} 支持 {adc}";
                    addPeripheral("ADC",instance,$"{instance} 模拟采样","检测到电阻式传感器或电位器，采样参数需按量程确认。",evidence,SchematicConfidence.Probable);
                    addPin(cp,adc,SchematicConfidence.Probable,evidence,"建议 ADC 采样，确认传感器实际用途和电压范围。",false,false);
                    continue;
                }
            }

            // Named device interrupt/reset/enable pins establish the direction independently of generic net names.
            var input=endpoints.FirstOrDefault(e=>Regex.IsMatch(Normalize(e.Pin.Name),@"^(?:INT[0-9]?|IRQ[0-9]?|DRDY|DATARDY|ALERT|BUSY|FAULT|PGOOD|PWRGOOD)N?$")&&
                !IsSwitch(e.Component)&&!IsResistor(e.Component));
            if(input is not null&&Regex.IsMatch(cp.Net,@"(?:INT|IRQ|DRDY|DATARDY|ALERT|BUSY|FAULT|PGOOD|PWRGOOD)",RegexOptions.IgnoreCase))
            {
                bool activeLow=Regex.IsMatch(cp.Net,@"(?:^~|^/|[_-]N$|[_-]B$|[_-]L$)",RegexOptions.IgnoreCase)||Regex.IsMatch(input.Pin.Name,@"(?:^~|^/|#$|_N$)");
                if(activeLow&&external.Up&&cp.Definition.Functions.Contains("GPIO_Interrupt"))
                {
                    if(addPin(cp,"GPIO_Interrupt",SchematicConfidence.Confirmed,input.Path,"有外部上拉的低有效中断信号，使用下降沿触发。",false,false))pins[cp.Gpio].InterruptMode="Falling";
                }
                else addPin(cp,"GPIO_Input",SchematicConfidence.Probable,input.Path,"器件状态/中断输出接 MCU，默认输入；可按器件协议设置触发方式。",false,false);
                continue;
            }
            var output=endpoints.FirstOrDefault(e=>Regex.IsMatch(Normalize(e.Pin.Name),@"^(?:RST|RESET|RESETN|RSTN|EN|ENABLE|SHDN|SHUTDOWN|STBY|SLEEP|CE|CSN)$")&&
                !IsSwitch(e.Component)&&!IsMux(e.Component)&&!IsResistor(e.Component));
            if(output is not null&&Regex.IsMatch(cp.Net,@"(?:RST|RESET|ENABLE|(?:^|[_-])EN(?:$|[_-])|SHDN|STBY|SLEEP)",RegexOptions.IgnoreCase))
            {
                bool? initial=external.Up&&!external.Down?true:external.Down&&!external.Up?false:null;
                if(addPin(cp,"GPIO_Output",SchematicConfidence.Probable,output.Path,"器件控制输入，沿用外部默认电平；请核对使能或复位极性。",false,false)&&initial.HasValue)pins[cp.Gpio].InitialHigh=initial.Value;
                continue;
            }
            var gate=endpoints.FirstOrDefault(e=>Regex.IsMatch(Normalize(e.Pin.Name),@"^(?:G|GATE|B|BASE)$")&&
                Regex.IsMatch(ComponentText(e.Component),@"MOSFET|NMOS|PMOS|NPN|PNP|晶体管|三极管|2N390[46]|AO340[01]|S80[56]0|S85[05]0",RegexOptions.IgnoreCase));
            if(gate is not null)
            {
                bool highSide=Regex.IsMatch(ComponentText(gate.Component),@"PMOS|PNP|2N3906|AO3401|S8550",RegexOptions.IgnoreCase);
                if(addPin(cp,"GPIO_Output",SchematicConfidence.Probable,gate.Path,"检测到晶体管驱动控制，建议 GPIO 输出；初始电平需核对实际电路。",false,false))pins[cp.Gpio].InitialHigh=external.Up&&!external.Down||!external.Down&&highSide;
            }
        }
    }
}
