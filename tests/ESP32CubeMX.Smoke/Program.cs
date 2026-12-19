using System.Net;
using System.Security.Cryptography;
using System.Text;
using ESP32CubeMX.Core;
using ESP32CubeMX.Updater;

int checks=0;
void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);checks++;}
bool Errors(ProjectConfig p)=>ConfigValidator.Validate(p).Any(d=>d.Severity=="错误");
var output=Path.GetFullPath(args.FirstOrDefault()??Path.Combine(Path.GetTempPath(),"ESP32CubeMX-tests-"+Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
Check(ChipCatalog.All.Count==10,"10 official ESP-IDF targets");
foreach(var chip in ChipCatalog.All)
    Check(chip.Pins.Select(p=>p.Number).Distinct().Count()==chip.Pins.Count && !Errors(new(){Target=chip.Target,CpuFrequencyMHz=chip.CpuFrequenciesMHz.Max()}),chip.Target+" catalog");
Check(PackageCatalog.All.Count==17,"12 physical SoC packages and 5 module layouts");
foreach(var package in PackageCatalog.All)
    Check(package.Pins.Select(p=>p.Number).SequenceEqual(Enumerable.Range(1,package.Pins.Count))&&package.Pins.Count==package.SideCounts.Sum()+1,
        package.Id+" physical pad numbering");
Check(PackageCatalog.ForTarget("esp32s3").First().Pins.Single(p=>p.Number==5).Gpio==0,"S3 physical pad 5 maps to GPIO0");
foreach(var package in PackageCatalog.All)
{
    var g=package.Geometry;
    var first=package.GetPadGeometry(package.Pins[0]);var second=package.GetPadGeometry(package.Pins[1]);
    Check(g.WidthMm>0&&g.HeightMm>0&&Math.Abs((second.Ymm-first.Ymm)-g.PitchMm)<.00001,package.Id+" physical body and pitch");
}
var moduleProject=new ProjectConfig{PackageId="esp32s3-wroom1",Pins=[new(){Pin=33,Function="GPIO_Output"}]};
Check(Errors(moduleProject),"S3 WROOM-1 prohibits unexposed GPIO33");
var invalid=new ProjectConfig{Target="esp32",CpuFrequencyMHz=240,Pins=[new(){Pin=34,Function="GPIO_Output"}]};
Check(Errors(invalid),"ESP32 GPIO34 output blocked");
invalid.Pins=[new(){Pin=6,Function="GPIO_Input"}];Check(Errors(invalid),"Flash pin blocked");
invalid.Pins=[new(){Pin=4,Function="GPIO_Output"},new(){Pin=4,Function="GPIO_Input"}];Check(Errors(invalid),"pin collision");
var octal=new ProjectConfig{OctalMemory=true,Pins=[new(){Pin=35,Function="GPIO_Output"}]};Check(Errors(octal),"S3 Octal reserved pins");
var invalidPartitions=new ProjectConfig { Partitions=[new(){Name="factory",Type="app",Subtype="factory",Offset="0x9000",Size="1M"}] };
Check(Errors(invalidPartitions),"partition alignment");
var project=new ProjectConfig
{
    Name="mx_smoke",SdkPath=SdkRunner.Discover()??"",
    Pins=[new(){Pin=4,Function="GPIO_Output"},new(){Pin=5,Function="GPIO_Input",PullUp=true},new(){Pin=6,Function="UART1_TX"},new(){Pin=7,Function="UART1_RX"},new(){Pin=8,Function="I2C0_SDA",PullUp=true},new(){Pin=9,Function="I2C0_SCL",PullUp=true},new(){Pin=10,Function="SPI2_SCLK"},new(){Pin=11,Function="SPI2_MOSI"},new(){Pin=12,Function="SPI2_MISO"},new(){Pin=13,Function="SPI2_CS"},new(){Pin=14,Function="LEDC0_PWM"},new(){Pin=1,Function="ADC1_CH0"}],
    Peripherals=[new(){Kind="GPTimer",Instance="GPTimer0"}],
    Tasks=[new(){Name="worker0"}]
};
Check(!Errors(project),"mixed peripheral configuration");
Check(ConfigValidator.SuggestPin(project,"UART2_TX") is int suggested&&project.Pins.All(p=>p.Pin!=suggested),"automatic pin chooses unused GPIO");
string generated=Path.Combine(output,"firmware");
ProjectGenerator.Generate(project,generated);
Check(File.Exists(Path.Combine(generated,"components","esp32mx_config","esp32mx.c")),"code generation");
var loaded=ProjectStore.Load(Path.Combine(generated,"project.espmx"));Check(loaded.Pins.Count==project.Pins.Count,"project serialization");
string main=Path.Combine(generated,"main","main.c");File.AppendAllText(main,"\n/* preserved user code */\n");
ProjectGenerator.Generate(project,generated);Check(File.ReadAllText(main).Contains("preserved user code"),"regeneration preserves application");
string generatedCode=Path.Combine(generated,"components","esp32mx_config","esp32mx.c");
string code=File.ReadAllText(generatedCode);File.AppendAllText(generatedCode,"\n/* manual edit */");
try{ProjectGenerator.Generate(project,generated);Check(false,"manual edit conflict");}catch(IOException){Check(true,"manual edit conflict");}
File.WriteAllText(generatedCode,code);
byte[] payload=Encoding.UTF8.GetBytes("mock installer");string hash=Convert.ToHexString(SHA256.HashData(payload));
using(var manager=new UpdateManager(new(0,1,0),Path.Combine(output,"update"),new FakeHttp(payload,hash)))
{
    var release=await manager.CheckAsync();Check(release is { HasInstaller:true }&&release.Version==new Version(0,2,0),"dual-source release check");
    string path=await manager.DownloadAsync(release!);Check(UpdateManager.Verify(release!,path),"verified download");
    manager.Schedule(release!);
    Check(manager.Scheduled?.Tag=="v0.2.0","schedule pending update");
}
using(var manager=new UpdateManager(new(0,1,0),Path.Combine(output,"update"),new FakeHttp(payload,hash)))
    Check((await manager.CheckStartupAsync())?.Tag=="v0.2.0","restore deferred update");
Console.WriteLine($"{checks} checks passed; firmware: {generated}");
if(args.Contains("--idf"))
{
    if(string.IsNullOrEmpty(project.SdkPath))throw new Exception("ESP-IDF SDK not discovered");
    int exit=await SdkRunner.RunAsync(project.SdkPath,generated,["build"],Console.WriteLine);
    Check(exit==0,"ESP-IDF real firmware compile");
}

sealed class FakeHttp(byte[] payload,string hash):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        string url=request.RequestUri!.AbsoluteUri;
        if(url.Contains("/raw/"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if(url.Contains("/releases/latest"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent($"{{\"tag_name\":\"v0.2.0\",\"body\":\"test\",\"draft\":false,\"prerelease\":false,\"assets\":[{{\"name\":\"ESP32CubeMX-Setup.exe\",\"state\":\"uploaded\",\"size\":{payload.Length},\"digest\":\"sha256:{hash}\"}}]}}",Encoding.UTF8,"application/json")});
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)});
    }
}
