using ESP32CubeMX.Core;
using System.Text;

internal static class EngineeringTests
{
    public static async Task<int> RunAsync(string output,string sdk,bool build)
    {
        int checks=0;
        void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);checks++;}
        string dir=Path.Combine(output,"engineering");Directory.CreateDirectory(dir);
        var project=new ProjectConfig{Name="engineering_smoke",Target="esp32s3",SdkPath=sdk,PackageId="esp32s3-qfn56",Pins=
        [
            new(){Pin=4,Function="GPIO_Output",Label="LED1"},
            new(){Pin=5,Function="GPIO_Input",Label="KEY1",PullUp=true},
            new(){Pin=1,Function="ADC1_CH0",Label="SENSOR"},
            new(){Pin=6,Function="UART1_TX"},new(){Pin=7,Function="UART1_RX"},
            new(){Pin=8,Function="I2C0_SDA"},new(){Pin=9,Function="I2C0_SCL"},
            new(){Pin=10,Function="SPI2_SCLK"},new(){Pin=11,Function="SPI2_MOSI"},new(){Pin=12,Function="SPI2_MISO"},new(){Pin=13,Function="SPI2_CS"},
            new(){Pin=14,Function="GPIO_Output"},new(){Pin=15,Function="GPIO_Output"},new(){Pin=16,Function="GPIO_Output"},
        ],Tasks=[new(){Name="periodic_task",Core=0,Priority=5,PeriodMs=20,DeadlineMs=20,WorstExecutionUs=500}]};
        project.BoardDevices=BoardSupport.Infer(project).ToList();
        project.BoardDevices.Add(new(){Name="mux",Kind="Mux4051",Pins=new(){["S0"]=14,["S1"]=15,["S2"]=16,["Common"]=1}});
        var led=project.BoardDevices.Single(d=>d.Kind=="LED");var button=project.BoardDevices.Single(d=>d.Kind=="Button");
        project.ApplicationActions=[new(){Name="indicator",Kind="Blink",Device=led.Name},new(){Name="key_led",Kind="ButtonToLed",Device=button.Name,OutputDevice=led.Name},
            new(){Name="sample",Kind="ReadAnalog",Device=project.BoardDevices.Single(d=>d.Kind=="Analog").Name},new(){Name="mux_scan",Kind="MuxScan",Device="mux",Value=8},
            new(){Name="register_read",Kind="I2CRead",Device=project.BoardDevices.Single(d=>d.Kind=="I2CRegister").Name}];
        project.Verification=new(){EnableTargetAgent=true,TestUart="UART1",WritableTestPins=[4],HardwareTests=[new(){Name="ping",Kind="Ping"},new(){Name="recover",Kind="ProtocolRecovery"},new(){Name="loopback",Kind="GpioLoopback",Pin=5,OutputPin=4},new(){Name="timing",Kind="Timing",Value=0,Maximum=20000},new(){Name="i2c_error_recovery",Kind="I2cRecovery",Pin=0,Value=81,OutputPin=90}]};
        string datasheet=Path.Combine(dir,"manual.pdf");WritePdf(datasheet);
        var document=DatasheetLibrary.Import(datasheet,"TEST123",Path.Combine(dir,"cache"));
        Check(document.PageCount==1&&DatasheetLibrary.Search(document,"register",Path.Combine(dir,"cache")).Count>0,"PDF page evidence and local search");
        project.Datasheets.Add(document);
        var diagnostics=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        Check(diagnostics.Length==0,"engineering project validation: "+string.Join(" | ",diagnostics.Select(d=>d.Message)));
        string firmware=Path.Combine(output,"engineering-firmware");
        ProjectGenerator.Generate(project,firmware);
        Check(File.Exists(Path.Combine(firmware,"components","esp32mx_config","esp32mx_board.c"))&&File.Exists(Path.Combine(firmware,"components","esp32mx_config","esp32mx_hil.c")),"generated BSP and HIL agent");
        Check(RtosTiming.Analyze(project).Single().State=="估算可调度","RTOS response-time analysis");
        var report=await HardwareVerification.RunAsync(project,new LoopbackTransport(project));
        Check(report.Passed&&report.Timing.Count==1,"HIL protocol, GPIO loopback and trace with simulated transport");
        string pulse=Path.Combine(dir,"pulse.csv");File.WriteAllText(pulse,"TimestampUs,Level\n0,1\n500,0\n1000,1\n1500,0\n2000,1\n");
        Check(ReliabilityAnalysis.AnalyzePulseCsv(pulse,1000,1,1).Passed,"captured waveform frequency and jitter calculation");
        string trace=Path.Combine(dir,"trace.csv");File.WriteAllText(trace,"Task,Count,MaxExecutionUs,MaxResponseUs,MaxJitterUs,DeadlineMisses,StackWatermark\nperiodic_task,10,200,250,50,0,1024\n");
        Check(RtosTiming.ReadTrace(trace).Tasks.Single().Count==10,"RTOS trace CSV");
        string fault=Path.Combine(dir,"fault.csv");File.WriteAllText(fault,"Fault,InjectedUs,RecoveredUs,Success\nBus,1000,3000,true\n");
        Check(ReliabilityAnalysis.AnalyzeFaultCsv(fault,10).Single().Passed,"fault recovery CSV");
        var migrated=EspMigration.Plan(project,"esp32c3",PackageCatalog.ForTarget("esp32c3").First().Id,sdk);
        Check(migrated.Project.Target=="esp32c3"&&project.Target=="esp32s3"&&migrated.Mappings.Count>0,"ESP migration preview and original retained");
        var stm=Stm32Migration.Plan(project);
        string stmDir=Path.Combine(output,"stm32-f407");Stm32Migration.Export(project,stm,stmDir);
        Check(stm.Buses.Any(b=>b.Kind=="UART")&&File.Exists(Path.Combine(stmDir,"main.c"))&&File.Exists(Path.Combine(stmDir,"CMakeLists.txt")),"STM32F407VG HAL migration export");
        if(build)
        {
            var built=await FirmwareVerification.BuildAsync(firmware,Console.WriteLine);
            Check(built.Succeeded,"actual ESP-IDF firmware build, BSP + application + periodic RTOS + HIL");
        }
        return checks;
    }
    private static void WritePdf(string path)
    {
        const string line="BT /F1 12 Tf 50 700 Td (TEST123 register CTRL 0x01 timing 100 ns) Tj ET";
        string[] objects=["<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Kids [3 0 R] /Count 1 >>","<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",$"<< /Length {line.Length} >>\nstream\n{line}\nendstream"];
        var pdf=new StringBuilder("%PDF-1.4\n");var offsets=new List<int>();
        for(int i=0;i<objects.Length;i++){offsets.Add(pdf.Length);pdf.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");}
        int xref=pdf.Length;pdf.Append("xref\n0 6\n0000000000 65535 f \n");foreach(int offset in offsets)pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");File.WriteAllText(path,pdf.ToString(),Encoding.ASCII);
    }
    private sealed class LoopbackTransport(ProjectConfig project):IHardwareTestTransport
    {
        private int level;
        public string Description=>"simulated";
        public void Dispose(){}
        public Task<string> ExchangeAsync(string request,string prefix,int timeoutMs,CancellationToken token)
        {
            string command=request[prefix.Length..];
            string result=command switch
            {
                "HELLO"=>$"OK {project.Target} {project.Name} {HardwareVerification.Fingerprint(project)}",
                "PING"=>"OK PONG","INVALID_COMMAND"=>"ERR UNKNOWN","READ 5"=>$"OK {level}","TIMING 0"=>"OK periodic_task 10 200 250 50 0 1024","I2C_PROBE 0 90"=>"ERR NACK",_=>"OK"
            };
            if(command.StartsWith("WRITE 4 "))level=int.Parse(command.Split(' ')[2]);return Task.FromResult(result);
        }
    }
}
