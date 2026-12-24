using ESP32CubeMX.Core;
using K=ESP32CubeMX.Core.Stm32OfficialActionKind;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeAdcSimple(Stm32OfficialDatabase db)
    {
        var engine=new Stm32NativeEngine(db);
        foreach(var model in new[]{"STM32F103C8Tx","STM32F407VGTx"}){
            var device=db.LoadDevice(db.Entries.First(x=>x.ReferenceName==model));var adc=device.Peripherals.Single(i=>i.Instance=="ADC1");var profile=db.LoadProfile(adc);
            var initial=engine.Confirm(Stm32OfficialProjectStore.Create(device.Entry));if(!initial.Succeeded)throw new InvalidDataException(string.Join(";",initial.Errors));var p=initial.Project!;
            IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(p.VerifiedIoc);
            void Mode(string? mode,bool ok=true){
                string prev=p.VerifiedIoc;var r=engine.ChangePeripheralModeAsync(p,"ADC1",mode).GetAwaiter().GetResult();
                Check(r.Succeeded==ok,model+" ADC mode "+mode+" "+string.Join(";",r.Errors));
                if(ok)p=r.Project!;else Check(p.VerifiedIoc==prev,"ADC mode rejection preserves whole original record");
            }
            void Edit(Stm32OfficialAction action,bool ok=true){
                string prev=p.VerifiedIoc;var r=engine.Confirm(p,[action]);
                Check(r.Succeeded==ok,model+" "+action.Kind+" "+action.Target+" "+action.Name+" "+string.Join(";",r.Errors));
                if(ok)p=r.Project!;else Check(p.VerifiedIoc==prev,"ADC parameter rejection preserves whole original record");
            }
            Mode("IN0");var v=Ioc();var pin=Stm32IocDocument.ActivePins(p.VerifiedIoc).Single(x=>x.Value=="ADCx_IN0").Key;
            string sample=model.Contains("F103")?"ADC_SAMPLETIME_1CYCLE_5":"ADC_SAMPLETIME_3CYCLES";
            Check(v["ADC1.Rank-0#ChannelRegularConversion"]=="1"&&v["ADC1.Channel-0#ChannelRegularConversion"]=="ADC_CHANNEL_0"&&v["ADC1.SamplingTime-0#ChannelRegularConversion"]==sample&&v["ADC1.master"]=="1","actual regular conversion IOC rank, channel and device-specific default sampling");
            Check(device.Pins.Any(x=>x.Name==pin&&x.Signals.Any(s=>s.Name=="ADC1_IN0"))&&v["SH.ADCx_IN0.0"]=="ADC1_IN0,IN0","selected physical shared pad resolved to exact ADC1 channel");
            var rows=Stm32PeripheralParameters.Project(device,profile,["IN0"],v,[]);
            Check(rows.Any(x=>x.Parameter.Name=="SamplingTime"&&x.Editable&&x.Value==sample)&&rows.Any(x=>x.Parameter.Name=="Channel"&&!x.Editable&&x.Value=="ADC_CHANNEL_0")&&rows.Any(x=>x.Parameter.Name=="Rank"&&!x.Editable),"ADC regular channel and rank visible; only sampling editable");
            var longer=model.Contains("F103")?"ADC_SAMPLETIME_239CYCLES_5":"ADC_SAMPLETIME_480CYCLES";
            Edit(new(K.IpParameter,"ADC1","SamplingTime",longer));
            Check(Ioc()["ADC1.SamplingTime-0#ChannelRegularConversion"]==longer&&!Ioc().ContainsKey("ADC1.SamplingTime"),"ADC editor writes actual regular rank sampling key, not a fabricated flat value");
            Edit(new(K.IpParameter,"ADC1","Rank","2"),false);
            Edit(new(K.DmaAdd,"ADC1"));
            v=Ioc();var lane=v["Dma.ADC1.0.Instance"];
            Check(lane==(model.Contains("F103")?"DMA1_Channel1":"DMA2_Stream0")&&v["Dma.ADC1.0.PeriphDataAlignment"]=="DMA_PDATAALIGN_HALFWORD"&&v["Dma.ADC1.0.MemDataAlignment"]=="DMA_MDATAALIGN_HALFWORD","exact ADC route with XML-derived halfword memory/peripheral alignment");
            Check(v.ContainsKey("NVIC."+lane+"_IRQn"),"real ADC DMA interrupt registered");
            Edit(new(K.DmaParameter,"ADC1","Mode","DMA_CIRCULAR"),false);
            Mode("IN1",false);Mode(null,false);
            Edit(new(K.DmaDelete,"ADC1"));Mode("IN1");
            var now=Ioc();Check(now["ADC1.Channel-0#ChannelRegularConversion"]=="ADC_CHANNEL_1"&&now["ADC1.SamplingTime-0#ChannelRegularConversion"]==longer&&!Stm32IocDocument.ActivePins(p.VerifiedIoc).Values.Contains("ADCx_IN0"),"switch regular channel keeps sample time and releases old pin");
            if(model.Contains("F407"))Edit(new(K.IpParameter,"ADC1","Resolution","ADC_RESOLUTION_10B"));
            Mode(null);Check(!Stm32IocDocument.ActivePins(p.VerifiedIoc).Values.Any(s=>s.StartsWith("ADCx_"))&&!Ioc().ContainsKey("ADC1.Rank-0#ChannelRegularConversion"),"disable removes only native single-channel rank record");
            Mode("IN0");if(model.Contains("F407"))Check(Ioc()["ADC1.Resolution"]=="ADC_RESOLUTION_10B","reenabling retains prior independent ADC resolution");
            var prev=p;var manual=engine.Confirm(p,[new(K.Pin,Stm32IocDocument.ActivePins(p.VerifiedIoc).Single(x=>x.Value=="ADCx_IN0").Key,"GPIO_Output")]);
            Check(!manual.Succeeded&&p.VerifiedIoc==prev.VerifiedIoc,"manual GPIO change cannot silently discard selected ADC rank");
            var n=int.Parse(Ioc()["Mcu.IPNb"]);var legacy=Stm32OfficialProjectStore.Create(device.Entry);
            legacy.InitialIoc=p.VerifiedIoc.Replace("\r\n","\n").Replace("Mcu.IPNb="+n+"\n","Mcu.IPNb="+(n+1)+"\nMcu.IP"+n+"=ADC2\n",StringComparison.Ordinal)
                .Replace("SH.ADCx_IN0.ConfNb=1","SH.ADCx_IN0.ConfNb=2\nSH.ADCx_IN0.1=ADC2_IN0,IN0",StringComparison.Ordinal);
            if(device.Pins.Any(x=>x.Name==Stm32IocDocument.ActivePins(p.VerifiedIoc).Single(q=>q.Value=="ADCx_IN0").Key&&x.Signals.Any(s=>s.Name=="ADC2_IN0"))){
                var imported=engine.Confirm(legacy);Check(imported.Succeeded,"valid historical ADC1/ADC2 shared pad imports unchanged");
                var h=imported.Project!;Check(Stm32IocDocument.Parse(h.VerifiedIoc)["SH.ADCx_IN0.ConfNb"]=="2","legacy two concrete owners preserved");
                var refused=engine.ChangePeripheralModeAsync(h,"ADC1","IN1").GetAwaiter().GetResult();Check(!refused.Succeeded,"shared multi-ADC cannot be rewritten by single-channel solver");
                var fields=Stm32PeripheralParameters.Project(device,profile,["IN0"],Stm32IocDocument.Parse(h.VerifiedIoc),[]);
                Check(fields.All(x=>!x.Editable),"unsupported shared ADC import is readonly in its parameter sheet");
            }
        }
    }
}
