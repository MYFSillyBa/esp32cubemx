using System.Text.Json;

namespace ESP32CubeMX.Core;

public static class LegacyBusinessMigration
{
    /// <summary>Converts previously generated action templates into the portable business model.</summary>
    public static ProjectConfig Convert(ProjectConfig source)
    {
        var next=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(source,ProjectStore.Json),ProjectStore.Json)!;
        if(next.ApplicationActions.Count==0)return next;
        var program=next.Firmware??new FirmwareProgram{Description="迁移原工程业务动作"};
        foreach(var action in next.ApplicationActions)
        {
            string prefix="legacy_"+action.Name;
            if(prefix.Length>22)prefix=prefix[..22];
            string basis=prefix;int suffix=1;
            while(program.Jobs.Any(j=>j.Name==prefix)||program.Variables.Keys.Any(k=>k.StartsWith(prefix+"_",StringComparison.Ordinal))||program.Registers.Any(r=>r.Name==prefix+"_reg"))
                prefix=basis+"_"+suffix++;
            var job=new FirmwareJob{Name=prefix,PeriodMs=action.PeriodMs,DeadlineMs=action.PeriodMs,Priority=5,ExecutionUs=100};
            string value=prefix+"_value",status=prefix+"_ok",channel=prefix+"_ch";
            program.Variables[value]=0;
            void Read(string device,string register="")=>job.Steps.Add(new(){Op="Read",Variable=value,Device=device,Register=register,Status=status});
            void Write(string device,string operand)=>job.Steps.Add(new(){Op="Write",Device=device,A=operand});
            switch(action.Kind)
            {
                case "Blink":
                    job.Steps.Add(new(){Op="Calc",Variable=value,A=value,B="1",Operator="Xor"});Write(action.Device,value);break;
                case "ButtonToLed":
                    program.Variables[status]=0;Read(action.Device);
                    job.Steps.Add(new(){Op="If",A=status,B="0",Operator="Eq",Then=[new(){Op="Write",Device=action.OutputDevice,A=value}]});break;
                case "ReadAnalog":
                    program.Variables[status]=0;Read(action.Device);break;
                case "MuxScan":
                    program.Variables[channel]=0;Write(action.Device,channel);
                    if(next.BoardDevices.Single(d=>d.Name==action.Device).Pins.ContainsKey("Common")){program.Variables[status]=0;Read(action.Device);}
                    job.Steps.Add(new(){Op="Calc",Variable=channel,A=channel,B="1",Operator="Add"});
                    job.Steps.Add(new(){Op="Calc",Variable=channel,A=channel,B=action.Value.ToString(),Operator="Mod"});break;
                case "I2CRead":
                    program.Variables[status]=0;
                    string register=prefix+"_reg";
                    program.Registers.Add(new(){Name=register,Device=action.Device,Address=action.Register,Width=1,Access="RO",Evidence="原工程用户设置的寄存器"});
                    Read(action.Device,register);break;
                case "UartEcho":
                    program.Variables[status]=0;
                    var echo=new List<FirmwareStep>{new(){Op="Read",Variable=value,Device=action.Device,Status=status},
                        new(){Op="If",A=status,B="0",Operator="Eq",Then=[new(){Op="Write",Device=action.Device,A=value}]}};
                    job.Steps.Add(new(){Op="Repeat",Count=32,Then=echo});
                    job.Steps.Add(new(){Op="Repeat",Count=32,Then=echo});break;
                default:throw new InvalidOperationException("未知旧版业务动作 "+action.Kind);
            }
            program.Jobs.Add(job);
        }
        next.ApplicationActions=[];next.Firmware=program;return next;
    }
}
