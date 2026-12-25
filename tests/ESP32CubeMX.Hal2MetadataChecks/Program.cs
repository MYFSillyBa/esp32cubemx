using ESP32CubeMX.Core;
using System.Text.Json;
if(args.Length!=1)throw new ArgumentException("Specify a root containing the three official HAL2 DFP repositories.");
string root=args[0];int files=0,positions=0,bonds=0,signals=0,peripherals=0,protocols=0,irqs=0,dma=0,checks=0;
List<string> failures=[];
void Check(bool ok,string witness){if(!ok)throw new Exception(witness);checks++;}
foreach(var pack in Directory.EnumerateDirectories(root,"stm32*-dfp"))
{
    foreach(var file in Directory.EnumerateFiles(Path.Combine(pack,"Descriptors"),"*_pinout.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var p=Stm32Hal2Metadata.ReadPinout(json);
            Check(p.Positions.Count==json.GetProperty("package_pins").GetArrayLength(),"package positions preserved");
            Check(p.Bonds.Count==json.GetProperty("bonds").GetArrayLength(),"bond records preserved");
            Check(p.Signals.Count==json.GetProperty("signals").GetArrayLength(),"signal records preserved");
            Check(p.DiePads.Count==json.GetProperty("die_pads").EnumerateObject().Count(),"die pad metadata preserved");
            var pins=p.ToOfficialPins();
            Check(p.Positions.All(x=>pins.Any(b=>b.Position==x.Position)),"physical positions projected");
            Check(pins.All(x=>x.Variant=="HAL2_READ_ONLY"),"never a HAL1 edit model");
            foreach(var b in p.Bonds)Check(pins.Any(x=>x.Name==b.DiePad&&x.Position==b.Position),"exact physical bond");
            foreach(var s in p.Signals)
             if(s.FunctionType=="alternate"&&s.FunctionId.StartsWith("AF",StringComparison.Ordinal)&&int.TryParse(s.FunctionId[2..],out int af))
                Check(s.Alternate==af,"literal AF identifier preserved");
            var possible=p.Bonds.FirstOrDefault(b=>!b.HasSharing&&p.DiePads[b.DiePad].IsGpio&&p.Bonds.Count(x=>x.DiePad==b.DiePad)==1&&
               p.Bonds.Count(x=>x.Position==b.Position)==1&&p.SignalsForPad(b.DiePad).Count(s=>s.Name=="GPIO"&&s.FunctionType=="user_gpio")==1);
            if(possible is not null)
            {
                var good=new Stm32Hal2Route(possible.Position,possible.DiePad,"GPIO");
                Check(p.ValidatePhysicalRoutes([good]).Count==0,"declared independent GPIO route");
                Check(p.ValidatePhysicalRoutes([good,good]).Count>0,"duplicate bond conflict");
                Check(p.ValidatePhysicalRoutes([good with {Position="__MISSING__"}]).Count>0,"wrong physical position rejected");
                Check(p.ValidatePhysicalRoutes([good with {Signal="__UNDECLARED__"}]).Count>0,"unknown route rejected");
                Check(p.ValidatePhysicalRoutes([good with {Alternate=42}]).Count>0,"invented AF rejected");
            }
            files++;positions+=p.Positions.Count;bonds+=p.Bonds.Count;signals+=p.Signals.Count;
        } catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
    foreach(var file in Directory.EnumerateFiles(Path.Combine(pack,"Descriptors"),"*_peripherals.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadPeripherals(json);
            Check(data.Peripherals.Count==json.GetProperty("peripherals").GetArrayLength(),"peripheral records preserved");
            int actualProtocols=json.GetProperty("peripherals").EnumerateArray().Sum(p=>p.TryGetProperty("protocols",out var a)?a.GetArrayLength():0);
            Check(data.Peripherals.Sum(p=>p.Protocols.Count)==actualProtocols,"protocol groups preserved");
            int actualConnections=json.GetProperty("peripherals").EnumerateArray().Sum(p=>p.TryGetProperty("interconnect",out var a)?a.GetArrayLength():0);
            Check(data.Peripherals.Sum(p=>p.Connections.Count)==actualConnections,"DMA/IRQ/EXTI interconnect preserved");
            foreach(var p in data.Peripherals)
            {
                var profile=data.ProfileFor(p.Name);
                Check(profile.MissingReason is not null&&profile.SelectableModes!.Count==0,"HAL2 mode metadata not exposed as HAL1 editable recipe");
            }
            files++;peripherals+=data.Peripherals.Count;protocols+=actualProtocols;irqs+=data.Interrupts.Count();dma+=data.DmaConnections.Count();
        } catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
}
foreach(var pack in Directory.EnumerateDirectories(root,"stm32*-dfp"))
{
    var dir=Path.Combine(pack,"Descriptors");
    foreach(var file in Directory.EnumerateFiles(dir,"*_DMA.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadDma(json);
            Check(data.Instances.Count==json.GetProperty("instances").GetArrayLength(),"DMA instances preserved");
            Check(data.Links.Count==json.GetProperty("interconnect").GetArrayLength(),"DMA request/trigger links preserved");
            foreach(var instance in json.GetProperty("instances").EnumerateArray())
            {
                var parsed=data.Instances.Single(x=>x.Name==instance.GetProperty("name").GetString());
                Check(parsed.Channels.Select(c=>c.Name).SequenceEqual(instance.GetProperty("channels").EnumerateArray().Select(c=>c.GetProperty("name").GetString())),"DMA channel identity/order");
            }
            files++; Console.WriteLine("PASS "+Path.GetFileName(file)+" channels="+data.Instances.Sum(i=>i.Channels.Count)+" links="+data.Links.Count);
        }catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
    foreach(var file in Directory.EnumerateFiles(dir,"*_EXTI.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadExti(json);
            Check(data.Lines.Count==json.GetProperty("lines").GetArrayLength(),"EXTI lines preserved");
            foreach(var l in json.GetProperty("lines").EnumerateArray())
            {
                var parsed=data.Lines.Single(x=>x.LineId==l.GetProperty("line_id").GetString());
                Check(parsed.Sources.Count==l.GetProperty("interconnect").GetArrayLength(),"EXTI sources preserved");
            }
            files++; Console.WriteLine("PASS "+Path.GetFileName(file)+" lines="+data.Lines.Count);
        }catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
    foreach(var file in Directory.EnumerateFiles(dir,"*_NVIC.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadNvic(json);
            Check(data.Instances.Count==json.GetProperty("instances").GetArrayLength(),"NVIC instances preserved");
            foreach(var instance in json.GetProperty("instances").EnumerateArray())
            {
                var parsed=data.Instances.Single(x=>x.Instance==instance.GetProperty("instance").GetString());
                var rows=instance.GetProperty("interrupts").EnumerateArray().ToArray();
                Check(parsed.Interrupts.Count==rows.Length,"NVIC secure, non-secure or reserved vectors not discarded");
                for(int i=0;i<rows.Length;i++){
                    var original=rows[i];var mapped=parsed.Interrupts[i];var access=original.GetProperty("access");
                    Check(mapped.Name==original.GetProperty("name").GetString()&&mapped.Secure==access.GetProperty("secure").GetBoolean()&&
                        mapped.NonSecure==access.GetProperty("non_secure").GetBoolean(),"IRQ exact identity and access");
                    Check(mapped.Comment==original.GetProperty("$comment").GetString(),"IRQ documented source comment");
                    if(mapped.DocumentedIrqNumber is int irq)Check(mapped.Comment.EndsWith("irq_number="+irq),"IRQ number only literal source");
                }
            }
            files++;Console.WriteLine("PASS "+Path.GetFileName(file)+" vectors="+data.Instances.Sum(i=>i.Interrupts.Count));
        }catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
    foreach(var file in Directory.EnumerateFiles(dir,"*_limitations.json",SearchOption.AllDirectories))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadLimitations(json);
            Check(data.OrderCodes.Count==json.GetProperty("limitations").EnumerateObject().Count(),"exact order-code records preserved");
            foreach(var item in json.GetProperty("limitations").EnumerateObject())
            {
                var parsed=data.For(item.Name);
                Check(parsed is not null&&parsed.RemovedPeripherals.SequenceEqual(item.Value.GetProperty("removed_peripherals").EnumerateArray().Select(v=>v.GetString())),"exact SKU removed peripherals");
            }
            Check(data.For("__UNKNOWN__")==null,"unknown ordercode cannot claim no restrictions");
            files++;Console.WriteLine("PASS "+Path.GetFileName(file)+" ordercodes="+data.OrderCodes.Count);
        }catch(Exception e){failures.Add(Path.GetFileName(file)+": "+e.Message);}
    }
    var mappingPath=Path.Combine(dir,"peripheral_configuration_mapping.json");
    if(File.Exists(mappingPath))
    {
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(mappingPath));var json=doc.RootElement;
            var data=Stm32Hal2Metadata.ReadConfigurationMapping(json);
            Check(data.Elements.Count==json.GetProperty("configurable_elements").GetArrayLength(),"configuration mapping groups preserved");
            files++;Console.WriteLine("PASS "+Path.GetFileName(pack)+" configuration groups="+data.Elements.Count);
        }catch(Exception e){failures.Add(Path.GetFileName(mappingPath)+": "+e.Message);}
    }
}
foreach(var f in failures)Console.WriteLine("FAIL "+f);
Console.WriteLine($"Passed files={files}; package positions={positions}; bonds={bonds}; signals={signals}; peripherals={peripherals}; protocol groups={protocols}; interrupt links={irqs}; DMA links={dma}; checks={checks}; failures={failures.Count}");
return failures.Count==0&&files>0?0:1;
