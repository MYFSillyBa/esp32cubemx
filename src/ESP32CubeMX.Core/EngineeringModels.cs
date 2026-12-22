namespace ESP32CubeMX.Core;

public sealed record DatasheetFact(string Kind,string Name,string Value,int Page,string Evidence,bool Verified=false);
public sealed class DatasheetReference
{
    public string Part {get;set;}="";
    public string DocumentName {get;set;}="";
    public string Sha256 {get;set;}="";
    public int PageCount {get;set;}
    public List<int> OcrPages {get;set;}=[];
    public List<DatasheetFact> Facts {get;set;}=[];
}

public sealed class BoardDeviceConfig
{
    public string Name {get;set;}="device";
    public string Kind {get;set;}="LED";
    public string Model {get;set;}="";
    public string Reference {get;set;}="";
    public string BusInstance {get;set;}="";
    public string BusDevice {get;set;}="";
    public Dictionary<string,int> Pins {get;set;}=[];
    public bool ActiveLow {get;set;}
    public string Evidence {get;set;}="";
    public bool AutoDiscovered {get;set;}
}

public sealed class ApplicationAction
{
    public string Name {get;set;}="action";
    public string Kind {get;set;}="Blink";
    public string Device {get;set;}="";
    public string OutputDevice {get;set;}="";
    public int PeriodMs {get;set;}=500;
    public int Register {get;set;}
    public int Value {get;set;}
}

public sealed class VerificationConfig
{
    public bool EnableTargetAgent {get;set;}
    public string TestUart {get;set;}="UART0";
    public bool AllowResetTest {get;set;}
    public int InterruptBudgetUs {get;set;}=0;
    public List<int> WritableTestPins {get;set;}=[];
    public List<HardwareTestCase> HardwareTests {get;set;}=[];
}

public sealed class HardwareTestCase
{
    public string Name {get;set;}="ping";
    public string Kind {get;set;}="Ping";
    public int Pin {get;set;}=-1;
    public int OutputPin {get;set;}=-1;
    public int Value {get;set;}
    public int Minimum {get;set;}
    public int Maximum {get;set;}=4095;
    public int Iterations {get;set;}=1;
    public int TimeoutMs {get;set;}=1000;
}
