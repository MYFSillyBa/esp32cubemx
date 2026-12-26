using ESP32CubeMX.Core;

internal static class Stm32PinWorkflowTests
{

    public static async Task<int> AliasOfficialAsync(string folder,string? only=null)
    {
        var path=Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("STM32CubeMX not installed.");
        var db=Stm32OfficialDatabase.Open(path);var engine=new Stm32NativeEngine(db);int checks=0;
        async Task Case(string tag,string model,string alias,string signal,bool remap=false)
        {
            if(only is not null&&only!=tag)return;
            var item=db.Entries.Single(e=>e.Id==model);var d=db.LoadDevice(item);var pin=d.Pins.Single(p=>p.Name==alias);
            if(!Stm32OfficialPinAliases.TryToken(d,alias,out var token))throw new InvalidDataException("Missing trusted pin token for "+alias);
            var test=Stm32OfficialProjectStore.Create(item);
            var neighbor=d.Pins.First(p=>p.Position!=pin.Position && System.Text.RegularExpressions.Regex.IsMatch(p.Name,@"^P[A-Z]\d+$")&&p.IsIo&&
                d.Pins.Count(n=>n.Position==p.Position)==1&&Stm32OfficialPinEditing.Choices(p).Any(x=>x.Value=="GPIO_Input"));
            test.Actions.Add(new(Stm32OfficialActionKind.Pin,neighbor.Name,"GPIO_Input"));
            test.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,neighbor.Name,"GPIO_Label","NEIGHBOR_KEEP"));
            if(remap)
            {
                var sys=d.Peripherals.Single(ip=>ip.Instance=="SYS");
                if(pin.Variant!="PINREMAP"||!db.LoadProfile(sys).Modes.Any(m=>m.Name==pin.Variant))throw new InvalidDataException("Host model lacks the official C0 PINREMAP mode.");
                test.Actions.Add(new(Stm32OfficialActionKind.Mode,"SYS",pin.Variant));
            }
            test.Actions.Add(new(Stm32OfficialActionKind.Pin,alias,signal));
            test.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,alias,"GPIO_Label","ALIAS_OK"));
            test.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,alias,"GPIO_PuPd","GPIO_PULLUP"));
            if(signal=="GPIO_Output")test.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,alias,"PinState","GPIO_PIN_SET"));
            var run=await engine.ValidateAsync(test);
            File.WriteAllText(Path.Combine(folder,"alias-"+tag+".log"),run.Log);
            if(!run.Succeeded)throw new InvalidDataException($"FAIL: {tag} ({model}/{alias}): "+string.Join("; ",run.Errors.Take(10)));
            File.WriteAllText(Path.Combine(folder,"alias-"+tag+".ioc"),run.Ioc);
            var doc=Stm32IocDocument.Parse(run.Ioc);var map=Stm32IocDocument.ActivePins(run.Ioc);
            bool ok=map.TryGetValue(alias,out var s)&&s==signal&&map.TryGetValue(neighbor.Name,out var other)&&other=="GPIO_Input"&&
                Stm32IocDocument.GetValue(doc,neighbor.Name+".GPIO_Label")=="NEIGHBOR_KEEP"&&
                Stm32IocDocument.GetValue(doc,alias+".GPIO_Label")=="ALIAS_OK"&&Stm32IocDocument.GetValue(doc,alias+".GPIO_PuPd")=="GPIO_PULLUP"&&
                (signal!="GPIO_Output"||Stm32IocDocument.GetValue(doc,alias+".PinState")=="GPIO_PIN_SET");
            if(remap)ok&=!map.ContainsKey("PA11 [PA9]")&&doc.Any(k=>k.Key.StartsWith("VP_SYS_",StringComparison.Ordinal)&&k.Value.Contains("PINREMAP",StringComparison.Ordinal));
            if(!ok)throw new InvalidDataException($"FAIL: {tag} snapshot did not preserve the exact pin, ordinary GPIO attributes or neighbor.");
            Console.WriteLine($"PASS: {model} offline official alias '{alias}' (command {token}) -> {signal}, label ALIAS_OK, pull-up"+(signal=="GPIO_Output"?", high level":"")+$"; neighbor {neighbor.Name} unchanged"+(remap?"; declared SYS.PINREMAP active":""));++checks;
        }
        await Case("g030-osc","STM32G030C8Tx","PC14-OSC32_IN (PC14)","GPIO_Output");
        await Case("c011-default","STM32C011F6Px","PA11 [PA9]","GPIO_Input");
        await Case("c011-remap","STM32C011F6Px","PA9 [PA11]","GPIO_Output",true);
        await Case("f401-spaces","STM32F401CBUx","PH0 - OSC_IN","GPIO_Output");
        await Case("f407-tamper-gpio","STM32F407IEHx","PI8- ANTI TAMP2","GPIO_Input");
        if(checks==0)throw new ArgumentException("Unknown pin alias case: "+only);
        return checks;
    }

    public static int CheckCatalog(string? reportDirectory=null)
    {
        var root=Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("STM32CubeMX database not available.");
        var db=Stm32OfficialDatabase.Open(root);int pads=0,ios=0,signals=0,gpioModes=0,closed=0,sameNamePads=0,samePositionPads=0,sameNameIoPads=0,guardedPads=0,guardedValues=0;var guardedDevices=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kinds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blocked=new List<(string Model,string Package,string Name,string Position)>();
        foreach(var e in db.Entries)
        {
        var device=db.LoadDevice(e);var physical=device.Pins;
        sameNamePads+=physical.Where(p=>!p.IsVirtual).GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Sum(g=>g.Count()-1);
        sameNameIoPads+=physical.Where(p=>p.IsIo&&!p.IsVirtual).GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Sum(g=>g.Count()-1);
        samePositionPads+=physical.Where(p=>!p.IsVirtual&&!string.IsNullOrWhiteSpace(p.Position)).GroupBy(p=>p.Position,StringComparer.OrdinalIgnoreCase).Sum(g=>g.Count()-1);
        foreach(var pin in physical)
        {
            ++pads;if(pin.IsIo)++ios;
            var choices=Stm32OfficialPinEditing.Choices(pin);
            if(choices.Count==1)++closed;
            else if(!Stm32OfficialPinAliases.Addressable(device,pin.Name)){++guardedPads;guardedDevices.Add(e.Id);blocked.Add((e.Id,device.Entry.Package,pin.Name,pin.Position));}
            else guardedValues+=choices.Count(c=>!Stm32OfficialPinAliases.Addressable(device,pin.Name,c.Value));
            var values=choices.Select(c=>c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(values.Count!=choices.Count || !values.Contains("") || values.Contains("GPIO"))
                throw new InvalidDataException($"Duplicate or unresolved GPIO choice: {e.ReferenceName}/{pin.Name}");
            var declared=pin.Signals.Where(s=>s.Name=="GPIO").SelectMany(s=>s.IoModes.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var expanded=choices.Where(c=>c.GpioMode.Length!=0).Select(c=>c.GpioMode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(!declared.SetEquals(expanded))
                throw new InvalidDataException($"Lost/extra GPIO mode for {e.ReferenceName}/{pin.Name}. XML={string.Join(',',declared)}, editor={string.Join(',',expanded)}");
            var raw=pin.Signals.Where(s=>s.Name!="GPIO").DistinctBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var signal in raw)
                if(!choices.Any(c=>string.Equals(c.Value,signal.Name,StringComparison.OrdinalIgnoreCase)&&c.Alternate==signal.Alternate))
                    throw new InvalidDataException($"Lost official alternate function: {e.ReferenceName}/{pin.Name}/{signal.Name}");
            foreach(var c in choices.Where(c=>c.Value.Length>0&&c.GpioMode.Length==0))
                if(!raw.Any(s=>string.Equals(c.Value,s.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"Unverified alternate function: {e.ReferenceName}/{pin.Name}/{c.Value}");
            signals+=raw.Length;gpioModes+=expanded.Count;kinds.UnionWith(declared);
        }
        }
        if(reportDirectory is not null)
        {
            string Csv(string t)=>"\""+t.Replace("\"","\"\"")+"\"";
            var rows=new List<string>{"Model,Package,PhysicalPin,Position"};
            rows.AddRange(blocked.OrderBy(x=>x.Model).ThenBy(x=>x.Name).Select(x=>string.Join(',',Csv(x.Model),Csv(x.Package),Csv(x.Name),Csv(x.Position))));
            File.WriteAllLines(Path.Combine(reportDirectory,"pin-catalog-readonly.csv"),rows,new System.Text.UTF8Encoding(true));
        }
        if(blocked.Count>0)Console.WriteLine("Guard detail: "+string.Join("; ",blocked.GroupBy(x=>x.Name).OrderByDescending(g=>g.Count()).Take(18).Select(g=>$"{g.Key}: {g.Count()} (e.g. {g.First().Model})")));
        Console.WriteLine($"CLI boundary: {guardedPads} configurable pad records on {guardedDevices.Count} models use non-canonical names which remain read-only; {guardedValues} individual signals thereupon rejected on otherwise addressable pins.");
        Console.WriteLine($"Pad detail: {closed} have no selectable signal; repeated physical pad names beyond the first: {sameNamePads} ({sameNameIoPads} among I/O); repeated nonvirtual position beyond the first: {samePositionPads}.");
        Console.WriteLine($"PASS: {db.Entries.Count} official MCU records; {pads} pads ({ios} I/O); {signals} peripheral signal mappings and {gpioModes} GPIO mode mappings; no missing/extra signal, AF or GPIO choice. Modes: {string.Join(',',kinds.Order())}");
        return 1;
    }

    public static async Task<int> RunAsync(string output,bool runOfficial)
    {
        int checks=0;
        void Check(bool test,string label){if(!test)throw new InvalidDataException("FAIL: "+label);Console.WriteLine("PASS: "+label);checks++;}
        Stm32GpioReadbackTests.Run(Check);
        var p=new Stm32OfficialPin("PA9","68","I/O",[new("USART1_TX","",7),new("GPIO","Input,Output,Analog,EVENTOUT,EXTI",null)]);
        var options=Stm32OfficialPinEditing.Choices(p);
        Check(options[0].Value==""&&options.Any(x=>x.Value=="GPIO_Output")&&options.Any(x=>x.Value=="GPIO_EXTI9")&&options.Any(x=>x.Value=="EVENTOUT")&&options.Single(x=>x.Value=="USART1_TX").Alternate==7&&!options.Any(x=>x.Value=="GPIO"),"pin inspector expands actual MCU IOModes, preserves pin AF, starts with Unassigned");
        var mp=new Stm32OfficialPin("PB9","A1","I/O",[new("GPIO","Input,EXTI1,EXTI2",null)]);
        var low=new Stm32OfficialPin("PA1","1","I/O",[new("GPIO","LPInput,LPOutput",null)]);
        Check(Stm32OfficialPinEditing.Choices(mp).Select(c=>c.Value).SequenceEqual(["","GPIO_Input","GPIO_EXTI1_9","GPIO_EXTI2_9"])&&Stm32OfficialPinEditing.Choices(low).Select(c=>c.Value).SequenceEqual(["","LPGPIO_Input","LPGPIO_Output"]),"pin Inspector preserves separate MP2 EXTI controllers and low-power GPIO functions");
        const string rawPins="Mcu.Pin0=PA9\nPA9.Signal=GPIO_Input\nMcu.Pin1=PA10\nPA10.Signal=GPIO_Output\n";
        Check(Stm32IocDocument.ActivePins("Mcu.PinsNb=1\n"+rawPins).Keys.SequenceEqual(["PA9"])&&
            Stm32IocDocument.ActivePins("Mcu.PinsNb=0\n"+rawPins).Count==0,
            "CubeMX active pin count excludes stale tail entries (including a zero-pin project)");
        Check(Stm32IocDocument.ActivePins(rawPins).Count==2&&
            Stm32IocDocument.ActivePins("Mcu.PinsNb=unknown\n"+rawPins).Count==2&&
            Stm32IocDocument.ActivePins("Mcu.PinsNb=-1\n"+rawPins).Count==2,
            "legacy IOC files without a usable active pin count retain their actual listed pins");
        var project=new Stm32OfficialProject{DeviceId="STM32F407VGTx",ReferenceName="STM32F407VGTx",InitialIoc="Mcu.Pin0=PA9\nPA9.Signal=GPXTI9\nSH.GPXTI9.0=GPIO_EXTI9\nSH.GPXTI9.ConfNb=1\nPA9.GPIO_Label=OLD\n"};
        Check(Stm32OfficialPinEditing.Assignments(project)["PA9"]=="GPIO_EXTI9"&&Stm32OfficialPinEditing.Labels(project)["PA9"]=="OLD","imported IOC pin selection and label visible before official validation");
        project.Actions.Add(new(Stm32OfficialActionKind.Pin,"PA9","GPIO_Output"));
        project.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_Label","STATUS"));
        project.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_PuPd","GPIO_PULLUP"));
        Stm32OfficialPinEditing.SetLocked(project,"PA9",true);
        var file=Path.Combine(output,"official-editor-roundtrip.stmx"); Stm32OfficialProjectStore.Save(project,file);
        var loaded=Stm32OfficialProjectStore.Load(file);
        Check(Stm32OfficialPinEditing.Locked(loaded,"pa9")&&Stm32OfficialPinEditing.Assignments(loaded)["PA9"]=="GPIO_Output"&&
            Stm32OfficialPinEditing.Parameter(loaded,"PA9","GPIO_PuPd")=="GPIO_PULLUP"&& Stm32OfficialPinEditing.Labels(loaded)["PA9"]=="STATUS",
            "pin function, label, pull and local assignment lock survive STMX save/reopen");
        Check(Stm32OfficialPinEditing.Addressable("PA0-WKUP","GPIO_Output")&&!Stm32OfficialPinEditing.Addressable("PA9 [PA11]","GPIO_Output")&&
            !Stm32OfficialPinEditing.Addressable("PA9\nexit","GPIO_Output"),"unverified physical aliases remain read-only; trusted pin command grammar stays strict");
        Stm32OfficialPinEditing.SetLocked(loaded,"PA9",false);
        loaded.Actions.Add(new(Stm32OfficialActionKind.Pin,"PA9",""));
        Check(!Stm32OfficialPinEditing.Locked(loaded,"PA9")&&!Stm32OfficialPinEditing.Assignments(loaded).ContainsKey("PA9")&&!Stm32OfficialPinEditing.Labels(loaded).ContainsKey("PA9")&&
            Stm32ActionRules.RenderAction(loaded.Actions[^1])=="reset pin PA9"&&
            Stm32ActionRules.RenderAction(new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_Label",""))=="set gpio parameters PA9 GPIO_Label \"\"",
            "pin unlock and reset clear local values and emit the official per-pin commands");
        Check(!Stm32OfficialPinEditing.MatchesSnapshotSignal("GPIO_EXTI9","GPXTI9",Stm32IocDocument.Parse("SH.GPXTI9.ConfNb=0"))&&
            Stm32OfficialPinEditing.MatchesSnapshotSignal("GPIO_EXTI9","GPXTI9",Stm32IocDocument.Parse("SH.GPXTI9.0=GPIO_EXTI9")),
            "shared EXTI with no concrete source does not pass official snapshot validation");
        string? root=Stm32OfficialDatabase.DiscoverInstallation();
        if(root is null||!runOfficial)return checks;
        var db=Stm32OfficialDatabase.Open(root);var entry=db.Entries.Single(e=>e.Id=="STM32F407VGTx");
        var device=db.LoadDevice(entry);var gpio=db.LoadProfile(device.Peripherals.First(ip=>ip.Name=="GPIO"));
        var outputOption=Stm32OfficialPinEditing.Choices(device.Pins.Single(pin=>pin.Name=="PA9")).Single(c=>c.Value=="GPIO_Output");
        Check(Stm32PinGpioFields.For(gpio,outputOption).Any(f=>f.Parameter.Name=="PinState"&&f.Choices.Any(v=>v.Value=="GPIO_PIN_SET"))&&
            Stm32PinGpioFields.For(gpio,outputOption).Single(f=>f.Parameter.Name=="GPIO_ModeDefaultOutputPP").Choices.Select(v=>v.Value).ToHashSet().SetEquals(["GPIO_MODE_OUTPUT_PP","GPIO_MODE_OUTPUT_OD"]),
            "F407 official per-mode XML limits Output drive to push-pull/open-drain and exposes initial level");
        // Offline CubeMX only, no hardware or changes outside the test fixture.
        var test=Stm32OfficialProjectStore.Create(entry);
        test.Actions.AddRange([new(Stm32OfficialActionKind.Pin,"PA9","GPIO_Output"),new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_Label","LED_STATUS"),
            new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_PuPd","GPIO_PULLUP"),new(Stm32OfficialActionKind.GpioParameter,"PA9","PinState","GPIO_PIN_SET"),
            new(Stm32OfficialActionKind.Pin,"PA10","GPIO_EXTI10"),new(Stm32OfficialActionKind.Pin,"PB1","GPIO_Input"),new(Stm32OfficialActionKind.Pin,"PB1","")]);
        Stm32OfficialPinEditing.SetLocked(test,"PA9",true);
        var run=await new Stm32NativeEngine(db).ValidateAsync(test);
        var ioc=Stm32IocDocument.Parse(run.Ioc);
        if(!run.Succeeded)
        {
            File.WriteAllText(Path.Combine(output,"pin-f407-official.log"),run.Log);
            throw new InvalidDataException("F407 pin validation failed: "+string.Join(" | ",run.Errors.Take(12))+" (see pin-f407-official.log)");
        }
        File.WriteAllText(Path.Combine(output,"pin-f407-official.ioc"),run.Ioc);
        Check(run.Succeeded&&Stm32IocDocument.GetValue(ioc,"PA9.Signal")=="GPIO_Output"&&Stm32IocDocument.GetValue(ioc,"PA9.GPIO_Label")=="LED_STATUS"&&
            Stm32IocDocument.GetValue(ioc,"PA9.GPIO_PuPd")=="GPIO_PULLUP"&&Stm32IocDocument.GetValue(ioc,"PA9.PinState")=="GPIO_PIN_SET"&&
            Stm32OfficialPinEditing.MatchesSnapshotSignal("GPIO_EXTI10",Stm32IocDocument.GetValue(ioc,"PA10.Signal")??"",ioc)&&!Stm32IocDocument.ActivePins(run.Ioc).ContainsKey("PB1"),
            "live official F407 IOC retains output, label, pull, level and concrete EXTI while resetting only the selected neighbor");
        return checks;
    }
}
