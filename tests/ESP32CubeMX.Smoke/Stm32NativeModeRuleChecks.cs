using ESP32CubeMX.Core;

internal static class Stm32NativeModeRuleChecks
{
    internal static async Task<int> Run()
    {
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("Static database required"));
        var engine=new Stm32NativeEngine(db);int n=0;
        void C(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);Console.WriteLine("PASS "+label);n++;}
        Stm32OfficialProject New(string reference)
        {
            var r=engine.Confirm(Stm32OfficialProjectStore.Create(db.Entries.Single(e=>e.ReferenceName==reference)));
            C(r.Succeeded,"cold native "+reference+": "+string.Join(";",r.Errors));return r.Project!;
        }
        async Task<Stm32OfficialProject> Mode(Stm32OfficialProject p,string ip,string? mode)
        {
            var r=await engine.ChangePeripheralModeAsync(p,ip,mode);
            C(r.Succeeded,p.ReferenceName+" "+ip+" "+mode+": "+string.Join(";",r.Errors));return r.Project!;
        }
        string[] Signals(Stm32OfficialProject p,string ip)=>Stm32IocDocument.ActivePins(p.VerifiedIoc).Values.Where(v=>v.StartsWith(ip+"_",StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        void Shape(Stm32OfficialProject p,string ip,params string[] local)=>C(Signals(p,ip).SequenceEqual(local.Select(l=>ip+"_"+l).Order(StringComparer.Ordinal)),p.ReferenceName+" exact required signal tree "+ip+":"+string.Join(",",local));
        var shapes=new Dictionary<string,string[]>{
            ["Full_Duplex_Master"]=["MISO","MOSI","SCK"],["Full_Duplex_Slave"]=["MISO","MOSI","SCK"],
            ["Simplex_Bidirectional_Master"]=["MOSI","SCK"],["Simplex_Bidirectional_Slave"]=["MISO","SCK"],
            ["RX_Only_Simplex_Unidirect_Master"]=["MISO","SCK"],["RX_Only_Simplex_Unidirect_Slave"]=["MOSI","SCK"],
            ["TX_Only_Simplex_Unidirect_Master"]=["MOSI","SCK"],["TX_Only_Simplex_Unidirect_Slave"]=["MISO","SCK"]};
        foreach(string reference in new[]{"STM32F103C8Tx","STM32F407VGTx","STM32H723VGTx","STM32G474RETx","STM32G071RBTx","STM32L476RGTx"})
        {
            var p=New(reference);var d=db.LoadDevice(p.DeviceId);var ip=d.Peripherals.Single(i=>i.Instance=="SPI1");var profile=db.LoadProfile(ip);
            foreach(var (mode,required) in shapes)
            {
                p=await Mode(p,"SPI1",mode);Shape(p,"SPI1",required);
                var fixedValues=Stm32NativeModeRules.FixedSettings(profile,mode);var values=Stm32IocDocument.Parse(p.VerifiedIoc);
                C(fixedValues.Count==3&&fixedValues.All(v=>values.GetValueOrDefault("SPI1."+v.Key)==v.Value),reference+" fixed mode/direction metadata preserved");
                C(Stm32OfficialPeripheralEditing.ActiveModes(p,"SPI1").SequenceEqual(new[]{mode}),reference+" exact active mode after selection");
                if(reference=="STM32F103C8Tx")
                    C(Stm32IocDocument.ActivePins(p.VerifiedIoc).Where(x=>x.Value.StartsWith("SPI1_")).All(x=>Stm32NativeModeRules.IsDefaultF1Route(db,d,x.Key,x.Value)),reference+" no F1 mixed remap");
                if(reference=="STM32F103C8Tx"&&mode=="Full_Duplex_Slave")
                {
                    var assigned=Stm32IocDocument.ActivePins(p.VerifiedIoc);
                    foreach(var (signal,io) in new[]{("SPI1_MISO","AlternateFunctionOpenDrainAndPushPullDefaultPP"),("SPI1_MOSI","InputFloatingAndPullUp"),("SPI1_SCK","InputFloating")})
                    {
                        var pad=d.Pins.Single(x=>assigned.GetValueOrDefault(x.Name)==signal);
                        var pick=Stm32OfficialPinEditing.Choices(pad).Single(x=>x.Value==signal);
                        C(Stm32NativeModeRules.ResolveGpioChoice(db,d,pick,mode).GpioMode==io,"F1 actual slave IOMode "+signal);
                    }
                    string sck=assigned.Single(x=>x.Value=="SPI1_SCK").Key;
                    var invalidInput=engine.Confirm(p,[new(Stm32OfficialActionKind.GpioParameter,sck,"GPIO_Mode","GPIO_MODE_OUTPUT_PP")]);
                    C(!invalidInput.Succeeded,"F1 actual slave input clock rejects output GPIO mode");
                }

                var rows=Stm32PeripheralParameters.Project(d,profile,[mode],values,[]);
                C(rows.Where(row=>row.Parameter.Name=="Mode").All(row=>!row.Editable&&row.Value==fixedValues["Mode"]),reference+" hardware mode is fixed or hidden, not a free parameter");
                var bad=engine.Confirm(p,[new(Stm32OfficialActionKind.IpParameter,"SPI1","Mode",fixedValues["Mode"]=="SPI_MODE_MASTER"?"SPI_MODE_SLAVE":"SPI_MODE_MASTER")]);
                C(!bad.Succeeded,reference+" no contradictory mode parameter transaction");
            }
            p=await Mode(p,"SPI1",null);Shape(p,"SPI1");
            C(!Stm32IocDocument.Parse(p.VerifiedIoc).ContainsKey("SPI1.Mode"),reference+" removing mode removes derived fixed field only");
        }
        var l4=New("STM32L476RGTx");
        foreach(var (mode,signals,vm) in new (string,string[],string)[]{
            ("Asynchronous",["TX","RX"],"VM_ASYNC"),("Synchronous",["TX","RX","CK"],"VM_SYNC"),
            ("Half_duplex(single_wire_mode)",["TX"],"VM_ASYNC")})
        {
            l4=await Mode(l4,"USART1",mode);Shape(l4,"USART1",signals);
            C(Stm32IocDocument.Parse(l4.VerifiedIoc).GetValueOrDefault("USART1.VirtualMode")==vm,"L476 serial mode round-trip "+mode);
        }
        l4=await Mode(l4,"USART1",null);Shape(l4,"USART1");
        var carry=New("STM32F407VGTx");carry=await Mode(carry,"SPI1","Full_Duplex_Master");
        var edited=engine.Confirm(carry,[new(Stm32OfficialActionKind.IpParameter,"SPI1","DataSize","SPI_DATASIZE_16BIT")]);
        C(edited.Succeeded,"verified SPI DataSize explicitly configured");carry=edited.Project!;
        carry=await Mode(carry,"SPI1",null);carry=await Mode(carry,"SPI1","Full_Duplex_Master");
        C(Stm32IocDocument.Parse(carry.VerifiedIoc).GetValueOrDefault("SPI1.DataSize")=="SPI_DATASIZE_16BIT","disable/re-enable retains compatible explicit SPI parameter");

        var f=New("STM32F407VGTx");f=await Mode(f,"USART1","Asynchronous");f=await Mode(f,"USART2","Asynchronous");
        f=await Mode(f,"USART1","Synchronous");Shape(f,"USART1","CK","RX","TX");Shape(f,"USART2","RX","TX");
        C(Stm32IocDocument.Parse(f.VerifiedIoc).GetValueOrDefault("USART1.VirtualMode")=="VM_SYNC","historical F407 synchronous mode fixed parameter");
        var actual=Stm32IocDocument.ActivePins(f.VerifiedIoc);
        C(actual.GetValueOrDefault("PA8")=="USART1_CK"&&actual.GetValueOrDefault("PA9")=="USART1_TX"&&actual.GetValueOrDefault("PA10")=="USART1_RX","historical F407 synchronous default pins");
        f=await Mode(f,"USART1","Half_duplex(single_wire_mode)");Shape(f,"USART1","TX");Shape(f,"USART2","RX","TX");
        var lockProject=New("STM32F103C8Tx");var lockEdit=engine.Confirm(lockProject,[new(Stm32OfficialActionKind.Pin,"PA5","GPIO_Output")]);
        C(lockEdit.Succeeded,"F1 default SCK occupied by manual GPIO");lockProject=lockEdit.Project!;
        Stm32OfficialPinEditing.SetLocked(lockProject,"PA5",true);string before=lockProject.VerifiedIoc;
        var refused=await engine.ChangePeripheralModeAsync(lockProject,"SPI1","Full_Duplex_Master");
        C(!refused.Succeeded&&lockProject.VerifiedIoc==before,"F1 no silent mixed-remap assignment with default SCK occupied");
        var badRemap=engine.Confirm(New("STM32F103C8Tx"),[new(Stm32OfficialActionKind.Pin,"PB3","SPI1_SCK")]);
        C(!badRemap.Succeeded,"manual F1 nondefault remap rejected");
        var c1=New("STM32F103C8Tx");string can=db.LoadDevice(c1.DeviceId).Peripherals.Single(i=>i.Name=="CAN").Instance;c1=await Mode(c1,can,"CAN_Activate");Shape(c1,can,"RX","TX");
        var c4=New("STM32F407VGTx");c4=await Mode(c4,"CAN1","CAN_Activate");c4=await Mode(c4,"CAN2","CAN_Activate");Shape(c4,"CAN1","RX","TX");Shape(c4,"CAN2","RX","TX");
        // The true H7 descriptor supplies same-number SPI and I2S; importing active I2S must
        // not silently pass the SPI parent's !I2S#_Used condition.
        var h=New("STM32H723VGTx");var hd=db.LoadDevice(h.DeviceId);var pair=hd.Peripherals.FirstOrDefault(p=>p.Name=="SPI"&&hd.Peripherals.Any(q=>q.Instance=="I2S"+p.Instance[3..]));
        if(pair is not null)
        {
            var activeSpi=await Mode(h,pair.Instance,"Full_Duplex_Master");
            var occupied=Stm32IocDocument.ActivePins(activeSpi.VerifiedIoc);
            var i2sPad=hd.Pins.Where(p=>p.IsIo&&!occupied.ContainsKey(p.Name)).SelectMany(p=>p.Signals
                .Where(s=>s.Name.StartsWith("I2S"+pair.Instance[3..]+"_",StringComparison.Ordinal)).Select(s=>(Pin:p.Name,Signal:s.Name))).FirstOrDefault();
            C(i2sPad.Pin is not null,"actual unused I2S candidate exists alongside selected SPI");
            var manualConflict=engine.Confirm(activeSpi,[new(Stm32OfficialActionKind.Pin,i2sPad.Pin!,i2sPad.Signal!)]);
            C(!manualConflict.Succeeded,"manual I2S assignment cannot bypass active SPI mutual exclusion");

            var map=new Dictionary<string,string>(Stm32IocDocument.Parse(h.VerifiedIoc));int count=int.Parse(map["Mcu.IPNb"]);
            map["Mcu.IP"+count]="I2S"+pair.Instance[3..];map["Mcu.IPNb"]=(count+1).ToString();
            var imported=Stm32OfficialProjectStore.Create(hd.Entry);imported.InitialIoc=Stm32NativeEngine.Serialize(map);
            var iv=engine.Confirm(imported);C(iv.Succeeded,"historical unknown I2S remains preserved");
            string old=iv.Project!.VerifiedIoc;var conflict=await engine.ChangePeripheralModeAsync(iv.Project,pair.Instance,"Full_Duplex_Master");
            C(!conflict.Succeeded&&iv.Project.VerifiedIoc==old,"SPI/I2S parent constraint blocks transaction atomically");
        }
        return n;
    }
}
