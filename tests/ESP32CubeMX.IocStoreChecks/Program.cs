using System.Text;
using ESP32CubeMX.Core;

int checks = 0;
if (args.Length < 1 || args.Length > 2) throw new ArgumentException("Pass a fresh isolated output directory.");
string output = Path.GetFullPath(args[0]);
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    throw new ArgumentException("Test output directory must be empty.");
Directory.CreateDirectory(output);

void Require(bool ok, string message)
{
    if (!ok) throw new Exception("FAIL " + message);
    checks++;
    Console.WriteLine("PASS " + message);
}
void Refuse(string file, Stm32OfficialProject p, string message, bool allow = true)
{
    byte[]? before = File.Exists(file) ? File.ReadAllBytes(file) : null;
    bool refused = false;
    try { Stm32OfficialIocStore.SaveVerified(file, p, allow); }
    catch (InvalidDataException) { refused = true; }
    Require(refused && (before is null ? !File.Exists(file) :
        File.Exists(file) && before.AsSpan().SequenceEqual(File.ReadAllBytes(file))), message);
}
string Ioc(string model = "STM32H723VGTx", string? context = null, string pin = "PA9", string level = "GPIO_PIN_SET", string? header=null)
{
    var fields = new Dictionary<string, string>
    {
        ["File.Version"]="6", ["Mcu.Name"]=model, ["Mcu.UserName"]=model,
        ["Mcu.Family"]="STM32H7", ["Mcu.Package"]="LQFP100",
        ["Mcu.PinsNb"]="1", ["Mcu.Pin0"]=pin, ["Mcu.IPNb"]="1", ["Mcu.IP0"]="GPIO",
        [pin+".Signal"]="GPIO_Output", [pin+".PinState"]=level,
        [pin+".GPIO_Label"]="中文信号"
    };
    if (context is not null) fields["Mcu.ContextProject"]=context;
    return (header is null ? "" : header+"\n") + Stm32NativeEngine.Serialize(fields);
}
Stm32OfficialProject Verified(string ioc)
{
    var p = new Stm32OfficialProject {
        Name = "isolated", ReferenceName = "STM32H723VGTx", DeviceId = "fake-test-id",
        InitialIoc = ioc, VerifiedIoc = ioc, ValidationSource = "Native"
    };
    p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
    return p;
}
string PathFor(string filename) => Path.Combine(output, filename);
void Existing(string filename,string content) => File.WriteAllText(PathFor(filename),content,new UTF8Encoding(false));
var p = Verified(Ioc());
string primary = PathFor("fresh.ioc");
Stm32OfficialIocStore.SaveVerified(primary,p);
Require(File.ReadAllBytes(primary).AsSpan().SequenceEqual(new UTF8Encoding(false).GetBytes(p.VerifiedIoc)), "writes exact validated properties, no JSON or BOM");
Require(Stm32IocDocument.ActivePins(File.ReadAllText(primary))["PA9"]=="GPIO_Output","readable native pin configuration");
var originalTime=File.GetLastWriteTimeUtc(primary);
Stm32OfficialIocStore.SaveVerified(primary,p);
Require(File.GetLastWriteTimeUtc(primary)==originalTime,"same bytes no-op");
var updated=Verified(Ioc(level:"GPIO_PIN_RESET"));
Refuse(primary,updated,"default refuses different existing same-device content",false);
Stm32OfficialIocStore.SaveVerified(primary,updated,true);
Require(Stm32IocDocument.Parse(File.ReadAllText(primary))["PA9.PinState"]=="GPIO_PIN_RESET","explicit same-device overwrite changes only selected verified content");
Refuse(PathFor("new.stmx"),p,"wrong extension cannot create file");
Refuse(PathFor("new.ioc2"),p,"cannot create fake CubeMX2 IOC2");
var stale=Verified(Ioc()); stale.Name="edited";
Refuse(primary,stale,"rejects stale fingerprint");
var unverified=Verified(Ioc());unverified.ValidationSource="NativeReadOnly";
Refuse(primary,unverified,"rejects read-only or unverified snapshots");
var pending=Verified(Ioc());pending.Actions.Add(new(Stm32OfficialActionKind.Pin,"PA1","GPIO_Output"));
pending.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(pending);
Refuse(primary,pending,"rejects pending edits even with calculated fingerprint");
var tampered=Verified(Ioc());tampered.VerifiedIoc=Ioc(pin:"PB1");
Refuse(primary,tampered,"rejects snapshot not equal to committed native baseline");
var incompatible=Verified(Ioc(model:"STM32H743VGTx"));
Refuse(primary,incompatible,"rejects project and IOC device mismatch");
var contextual=Verified(Ioc(context:"FullSecure"));contextual.ContextProjectName="SecureNSecure";
contextual.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(contextual);
Refuse(primary,contextual,"rejects project and IOC context mismatch");
foreach (var (file,content,reason) in new[] {
    ("foreign.ioc","{\"FormatVersion\":2}","rejects JSON renamed .ioc"),
    ("foreign2.ioc","<File.Version>6</File.Version>","rejects XML renamed .ioc"),
    ("binary.ioc","File.Version=6\0","rejects binary-like content"),
    ("invalid.ioc","File.Version=6\nMcu.UserName=STM32H723VGTx","rejects incomplete identity"),
    ("other.ioc",Ioc(model:"STM32H743VGTx"),"rejects other chip"),
    ("security.ioc",Ioc(context:"FullSecure"),"rejects differing security context"),
    ("package.ioc",Ioc().Replace("LQFP100","BGA100"),"rejects differing package"),
    ("version.ioc",Ioc().Replace("File.Version=6","File.Version=99"),"rejects differing format version"),
    ("truncated.ioc",Ioc().Replace("Mcu.Pin0=PA9\n",""),"rejects missing active pin"),
    ("no-signal.ioc",Ioc().Replace("PA9.Signal=GPIO_Output\n",""),"rejects missing signal"),
    ("missing-ip.ioc",Ioc().Replace("Mcu.IP0=GPIO\n",""),"rejects missing active peripheral")
}) { Existing(file,content);Refuse(PathFor(file),p,reason); }
Require(!Directory.EnumerateFiles(output,"*.tmp").Any(),"no leftover temporary write");
if (args.Length == 2)
{
    // An actual prior native application snapshot is opened read-only, never changed.
    string fixture = Path.GetFullPath(args[1]);
    byte[] originalFixture = File.ReadAllBytes(fixture);
    var realProject = Stm32OfficialProjectStore.Load(fixture);
    string realIoc = PathFor("real-native-fixture.ioc");
    Stm32OfficialIocStore.SaveVerified(realIoc, realProject);
    var properties = Stm32IocDocument.Parse(File.ReadAllText(realIoc));
    Require(Stm32IocDocument.IdentifyReference(properties)==realProject.ReferenceName &&
        File.ReadAllText(realIoc)==realProject.VerifiedIoc, "actual 1.4.9 native verified snapshot preserved as real IOC");
    Require(originalFixture.AsSpan().SequenceEqual(File.ReadAllBytes(fixture)), "historical fixture remains byte unchanged");
}
Console.WriteLine($"{checks} isolated IOC storage checks passed.");
