using System.Net;
using System.Text;
using System.Text.Json;
using ESP32CubeMX.Core;

internal static class PortableFirmwareTests
{
    public static async Task<int> RunAsync(string output,string sdk,bool actualCompile,bool actualRepair=false,string? hostCompiler=null,string? staticCompiler=null,string? repairCache=null)
    {
        int checks=0;
        void Check(bool condition,string label)
        {
            if(!condition)throw new Exception("FAIL: "+label);
            Console.WriteLine("PASS: "+label);checks++;
        }
        string folder=Path.Combine(output,"portable");Directory.CreateDirectory(folder);
        var project=new ProjectConfig{Name="portable_smoke",Target="esp32s3",PackageId="esp32s3-qfn56",SdkPath=sdk,
            Pins=[new(){Pin=4,Function="GPIO_Output",Label="LED1"},new(){Pin=5,Function="GPIO_Input",Label="KEY1",PullUp=true},
                new(){Pin=6,Function="UART1_TX"},new(){Pin=7,Function="UART1_RX"},
                new(){Pin=8,Function="I2C0_SDA"},new(){Pin=9,Function="I2C0_SCL"},
                new(){Pin=10,Function="SPI2_SCLK"},new(){Pin=11,Function="SPI2_MOSI"},new(){Pin=12,Function="SPI2_MISO"},new(){Pin=13,Function="SPI2_CS"},
                new(){Pin=1,Function="ADC1_CH0",Label="SENSOR"},new(){Pin=14,Function="GPIO_Interrupt",InterruptMode="Rising"}],
            Tasks=[new(){Name="worker",PeriodMs=20,DeadlineMs=20,WorstExecutionUs=200,Core=1,Priority=5}]};
        project.BoardDevices=BoardSupport.Infer(project).ToList();
        var led=project.BoardDevices.Single(d=>d.Kind=="LED").Name;
        var i2c=project.BoardDevices.Single(d=>d.Kind=="I2CRegister").Name;
        var spi=project.BoardDevices.Single(d=>d.Kind=="SPI").Name;
        string manual=Path.Combine(folder,"manual.txt");File.WriteAllText(manual,"CTRL 0x01 RW\nDATA 0x02 RO\nSCLK maximum 1 MHz");
        var reference=DatasheetLibrary.Import(manual,"TEST_SENSOR",Path.Combine(folder,"manual-cache"));
        project.Datasheets.Add(reference);
        var register=new FirmwareRegister{Name="ctrl",Device=i2c,Address=1,Access="RW",Width=2,DocumentSha256=reference.Sha256,Page=1,Evidence="CTRL 0x01 RW"};
        Check(DatasheetLibrary.VerifyRegister(project,register),"manual register evidence and address are checked");
        var wrong=new FirmwareRegister{Name="bad",Device=i2c,Address=9,DocumentSha256=reference.Sha256,Page=1,Evidence="CTRL 0x01 RW"};
        Check(!DatasheetLibrary.VerifyRegister(project,wrong),"invented register address is rejected");
        var program=new FirmwareProgram{Description="Sensor controller with safe fallback",Variables=new(){["sample"]=0,["state"]=0,["faults"]=0,["status"]=0,["counter"]=0},
            Registers=[register,new(){Name="spi_data",Device=spi,Address=2,Width=1,Access="RW",DocumentSha256=reference.Sha256,Page=1,Evidence="DATA 0x02 RO",SpiReadMask=128}],
            Jobs=[new(){Name="control",Priority=5,PeriodMs=100,DeadlineMs=80,ExecutionUs=500,Steps=
            [
                new(){Op="Read",Variable="sample",Device=i2c,Register="ctrl",Status="status"},
                new(){Op="If",A="status",B="0",Operator="Eq",Then=
                [
                    new(){Op="Set",Variable="state",A="0"},
                    new(){Op="If",A="sample",B="20",Operator="Ge",Then=[new(){Op="Write",Device=led,A="1"}],Else=[new(){Op="Write",Device=led,A="0"}]}
                ],Else=[new(){Op="Set",Variable="state",A="1"},new(){Op="Calc",Variable="faults",A="faults",B="1",Operator="Add"},new(){Op="Write",Device=led,A="0"}]},
                new(){Op="Repeat",Count=3,Then=[new(){Op="Calc",Variable="counter",A="counter",B="1",Operator="Add"}]}
            ]}],
            Scenarios=[new(){Name="normal_fault_recovery",DurationMs=200,
                Stimuli=[new(){AtMs=0,Device=i2c,Register="ctrl",Value=42},new(){AtMs=100,Device=i2c,Register="ctrl",Value=42,Fault="Nack",LatencyUs=90000},new(){AtMs=200,Device=i2c,Register="ctrl",Value=42}],
                Assertions=[new(){AtMs=0,Kind="Device",Name=led,Expected=1},new(){AtMs=100,Name="status",Expected=-1},new(){AtMs=100,Name="state",Expected=1},
                    new(){AtMs=100,Kind="Device",Name=led,Expected=0},new(){AtMs=100,Kind="DeadlineMisses",Name="control",Operator="Ge",Expected=1},
                    new(){AtMs=200,Name="state",Expected=0},new(){AtMs=200,Kind="Device",Name=led,Expected=1},
                    new(){AtMs=200,Name="faults",Expected=1},new(){AtMs=200,Name="counter",Expected=9}]}],
            ExtensionCode="void mx_logic_extension(uint32_t now_ms) { (void)now_ms; }"};
        // Respect the read-only register stated by the source.
        program.Registers[1].Access="RO";
        project.Firmware=program;
        var errors=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        Check(errors.Length==0,"portable project validation: "+string.Join(" | ",errors.Select(d=>d.Message)));
        var report=FirmwareSimulation.Run(project);
        Check(report.Passed&&report.Scenarios.Single().Jobs.Single().DeadlineMisses==1&&report.HasUnsimulatedExtension,"virtual normal/fault/recovery and deadline assertions");
        var copy=FirmwareProgramRules.Clone(program);copy.Scenarios[0].Assertions[0].Expected=0;project.Firmware=copy;
        Check(!FirmwareSimulation.Run(project).Passed,"a wrong assertion fails simulation");
        project.Firmware=program;
        Check(FirmwareProgramRules.Calculate("Mul",int.MaxValue,2)==int.MaxValue&&FirmwareProgramRules.Calculate("Div",int.MinValue,-1)==int.MaxValue,"portable arithmetic saturation");
        var newRegister=new FirmwareRegister{Name="ctrl",Device=i2c,Address=2,Width=2,Access="RO",DocumentSha256=reference.Sha256,Page=1,Evidence="DATA 0x02 RO"};
        var replacement=PeripheralReplacement.Plan(project,i2c,"TEST_SENSOR_NEW",82,100000,[newRegister]);
        Check(replacement.Project.Firmware!.Registers.Any(r=>r.Name=="ctrl"&&r.Address==2)&&replacement.Project.Peripherals.Any(p=>p.Instance=="I2C0"&&p.Parameters.GetValueOrDefault("DeviceAddress")=="82")&&project.Firmware.Registers[0].Address==1,"peripheral replacement updates bus/register while preserving original");
        var esp=EspMigration.Plan(project,"esp32c3",PackageCatalog.ForTarget("esp32c3").First().Id,sdk);
        Check(esp.Project.Tasks.Single().Core==0&&esp.Project.Tasks.Single().WorstExecutionUs>=200&&esp.Mappings.Any(m=>m.Item.Contains("RTOS"))&&esp.Project.Firmware is not null,"migration recalculates core, execution budget and dependencies");
        var stm=Stm32Migration.Plan(project);
        Check(stm.DmaRoutes.Count==2&&stm.DmaRoutes.Select(r=>(r.Controller,r.Stream)).Distinct().Count()==2&&stm.Tasks.Single().StackWords==1024&&stm.Pins.Any(p=>p.Function=="GPIO_Interrupt"),"STM32 DMA stream, NVIC/EXTI and FreeRTOS task migration");
        string stmDir=Path.Combine(folder,"stm32");Stm32Migration.Export(project,stm,stmDir);
        string espDir=Path.Combine(folder,"esp");ProjectGenerator.Generate(project,espDir);
        string espLogic=File.ReadAllText(Path.Combine(espDir,"components","esp32mx_config","mx_logic.c"));
        string stmLogic=File.ReadAllText(Path.Combine(stmDir,"mx_logic.c"));
        Check(espLogic.Contains("job_control")&&stmLogic.Contains("job_control")&&espLogic[(espLogic.IndexOf("#include",StringComparison.Ordinal))..].Replace("\r\n","\n")==stmLogic[(stmLogic.IndexOf("#include",StringComparison.Ordinal))..].Replace("\r\n","\n"),"same portable C code emitted for ESP and STM32");
        Check(File.ReadAllText(Path.Combine(espDir,"main","main.c")).Contains("esp32mx_logic_start")&&File.Exists(Path.Combine(stmDir,"FreeRTOSConfig.h")),"business application entry and FreeRTOS export");
        var legacySource=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(project))!;legacySource.Firmware=null;
        legacySource.ApplicationActions=[new(){Name="blink",Kind="Blink",Device=led}];
        var converted=LegacyBusinessMigration.Convert(legacySource);
        Check(converted.Firmware?.Jobs.Single().Steps.Any(s=>s.Op=="Write")==true&&legacySource.ApplicationActions.Count==1,"legacy business actions are converted without modifying source project");
        var oldProject=new ProjectConfig{Name="source_migration",Target="esp32s3",PackageId="esp32s3-qfn56",SdkPath=sdk,Pins=[new(){Pin=38,Function="GPIO_Output",Label="output"}]};
        string oldDirectory=Path.Combine(folder,"source-migration");ProjectGenerator.Generate(oldProject,oldDirectory);
        string main=Path.Combine(oldDirectory,"main","main.c");string original=File.ReadAllText(main).Replace("    /* USER CODE END Application */","    gpio_set_level(GPIO_NUM_38, 1); // GPIO_NUM_38\n    /* USER CODE END Application */");
        File.WriteAllText(main,original);
        var move=EspMigration.Plan(oldProject,"esp32c3",PackageCatalog.ForTarget("esp32c3").First().Id,sdk);
        Check(move.Diagnostics.All(d=>d.Severity!="错误"),"migration source fixture is valid");
        string migratedDirectory=Path.Combine(folder,"migrated-source");
        var sourceReport=FirmwareSourceMigration.ExportEsp(oldDirectory,move,migratedDirectory);
        string moved=File.ReadAllText(Path.Combine(migratedDirectory,"main","main.c"));
        int gpio=move.Project.Pins.Single().Pin;
        Check(moved.Contains($"gpio_set_level(GPIO_NUM_{gpio}, 1); // GPIO_NUM_38")&&File.ReadAllText(main)==original&&sourceReport.Any(r=>r.State=="用户代码已迁移"),"user code migrates exact SDK pin identifiers and preserves comments and original");
        if(hostCompiler is not null)
        {
            var native=await NativeFirmwareSimulation.RunAsync(project,hostCompiler,folder,Console.WriteLine);
            Check(native.Compiled&&native.Passed&&native.Assertions==8&&native.TimingAssertionsSkipped==1,"native C virtual-device execution matches model assertions");
        }
        var source=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(project))!;source.Firmware=null;
        var draft=FirmwareProgramRules.Clone(program);draft.ExtensionCode="void mx_logic_extension(uint32_t now_ms) { missing_symbol(now_ms); }";
        using var provider=new FakeFirmwareAi(draft,program);
        int builds=0,analyses=0;
        var ai=await FirmwareAssistant.DesignAsync(source,"实现传感器安全状态，CTRL 地址 0x01，DATA 地址 0x02。",new("https://test.invalid/v1","test",""),new(true,"cppcheck",staticCompiler??"mock",3),folder,Console.WriteLine,
            handler:provider,
            build:(dir,progress,token)=>
            {
                builds++;
                if(actualRepair)
                {
                    if(repairCache is not null){ProjectGenerator.Generate(ProjectStore.Load(Path.Combine(dir,"project.espmx")),repairCache);dir=repairCache;}
                    return FirmwareVerification.BuildAsync(dir,progress,token);
                }
                return Task.FromResult(new FirmwareBuildReport(source.Target,source.Name,"fake",builds>1,builds>1?0:1,1,"",builds==1?[new("ESP-IDF","error","mx_logic_extension.c",1,0,"implicit declaration of missing_symbol")]:[],""));
            },
            analyze:(dir,tool,exe,progress,token)=>{analyses++;return staticCompiler is not null?FirmwareVerification.AnalyzeAsync(repairCache??dir,tool,exe,progress,token):Task.FromResult(new StaticAnalysisReport(tool,true,0,[],"ok"));});
        Check(ai.Succeeded&&builds==2&&analyses==1&&ai.Attempts.Count==2&&provider.SawCompilerDiagnostic&&source.Firmware is null,(actualRepair?"actual ESP-IDF compiler failure and automatic repair loop with mocked AI":"AI simulated compiler failure and automatic repair loop"));
        if(actualCompile)
        {
            var built=await FirmwareVerification.BuildAsync(espDir,Console.WriteLine);
            Check(built.Succeeded,"actual ESP-IDF portable firmware build");
        }
        return checks;
    }
    private sealed class FakeFirmwareAi(FirmwareProgram first,FirmwareProgram second):HttpMessageHandler
    {
        private int round;
        public bool SawCompilerDiagnostic{get;private set;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            string input=await request.Content!.ReadAsStringAsync(cancellationToken);
            round++;
            if(round>1)
            {
                using var doc=JsonDocument.Parse(input);
                SawCompilerDiagnostic=doc.RootElement.GetProperty("messages").EnumerateArray().Where(m=>m.GetProperty("role").GetString()=="tool")
                    .Any(m=>m.GetProperty("content").GetString()?.Contains("missing_symbol")==true);
            }
            var options=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
            string arguments=JsonSerializer.Serialize(new{program=round==1?first:second},options);
            var choice=new{message=new{role="assistant",content="",tool_calls=new[]{new{id="tool_"+round,type="function",function=new{name="submit_firmware",arguments}}}},finish_reason="tool_calls"};
            string body=JsonSerializer.Serialize(new{choices=new[]{choice}},options);
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")};
        }
    }
}
