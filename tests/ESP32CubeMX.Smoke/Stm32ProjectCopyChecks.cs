using System.Text.Json;
using ESP32CubeMX.Core;

internal static class Stm32ProjectCopyChecks
{
    internal static int Run()
    {
        int n=0;
        void C(bool value,string name){if(!value)throw new Exception("FAIL: "+name);Console.WriteLine("PASS "+name);n++;}
        var project=new Stm32OfficialProject
        {
            FormatVersion=2,Name="CopyWitness",DeviceId="id",ReferenceName="STM32H723VGTx",
            Toolchain="Keil",FirmwarePath="D:/test",SplitPeripheralFiles=false,LibraryCopyMode="reference",Compiler="AC6",
            ContextProjectName="test-context",InitialIoc="Mcu.Pin0=PA11\n",VerifiedIoc="Mcu.Pin0=PA12\n",
            VerifiedFingerprint="fingerprint",ValidationSource="Native",
            Actions=[new(Stm32OfficialActionKind.Pin,"PA0","GPIO_Output")],
            PinEditLocks=["PA1"],AutomaticPeripheralPins=[new("FDCAN1","PA11","FDCAN1_RX")],
            ConfirmedPeripheralModes=new(StringComparer.OrdinalIgnoreCase){["FDCAN1"]=["FDCAN_Activate"]}
        };
        var expected=JsonSerializer.Serialize(project);
        var result=Stm32OfficialProjectStore.Clone(project);
        C(!ReferenceEquals(project,result)&&JsonSerializer.Serialize(result)==expected,"identical values for every serialized project field");
        C(result.ConfirmedPeripheralModes.ContainsKey("fdcan1"),"retain source dictionary's comparison semantics");
        C(!ReferenceEquals(result.ConfirmedPeripheralModes["FDCAN1"],project.ConfirmedPeripheralModes["FDCAN1"]),"deep mode-array copy");
        result.Name="changed";result.InitialIoc="changed";result.Actions[0]=new(Stm32OfficialActionKind.Mode,"SPI1","Full_Duplex_Master");
        result.PinEditLocks[0]="PA2";result.AutomaticPeripheralPins.Clear();result.ConfirmedPeripheralModes["FDCAN1"][0]="different";result.ConfirmedPeripheralModes["SPI1"]=["mode"];
        C(JsonSerializer.Serialize(project)==expected,"mutating copy leaves original metadata, IOC, actions, locks, routes and mode arrays unchanged");
        project.PinEditLocks.Add("PA3");project.ConfirmedPeripheralModes["FDCAN1"][0]="changed in source";
        C(result.PinEditLocks.Count==1&&result.ConfirmedPeripheralModes["FDCAN1"][0]=="different","mutating source leaves clone unchanged");
        var legacy=JsonSerializer.Deserialize<Stm32OfficialProject>("""{"Actions":null,"PinEditLocks":null,"AutomaticPeripheralPins":null,"ConfirmedPeripheralModes":null}""")!;
        var copiedLegacy=Stm32OfficialProjectStore.Clone(legacy);
        C(JsonSerializer.Serialize(legacy)==JsonSerializer.Serialize(copiedLegacy),"legacy explicit nulls retain JSON-clone semantics");
        return n;
    }
}
