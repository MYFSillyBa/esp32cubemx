using ESP32CubeMX.Core;
using K=ESP32CubeMX.Core.Stm32OfficialActionKind;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckExpandedAux(Stm32OfficialDatabase db)
    {
        var engine=new Stm32NativeEngine(db);
        foreach(var model in new[]{"STM32F103C8Tx","STM32F407VGTx","STM32G474RETx","STM32H723VGTx"}){
            var d=db.LoadDevice(db.Entries.First(x=>x.ReferenceName==model));
            Stm32OfficialProject Fresh(){
                var p=Stm32OfficialProjectStore.Create(d.Entry);var r=engine.Confirm(p);
                if(!r.Succeeded)throw new InvalidDataException(model+":"+string.Join(";",r.Errors));
                var q=r.Project!;var v=Stm32IocDocument.Parse(q.VerifiedIoc);
                Check(v.GetValueOrDefault("NVIC.HardFault_IRQn")=="true:0:0:false:false:true:false:false:false"&&v.GetValueOrDefault("NVIC.PriorityGroup")=="NVIC_PRIORITYGROUP_4",model+" new engine seeds verified core IRQ schema");
                return q;
            }
            void Mode(ref Stm32OfficialProject p,string ip,string name){
                var r=engine.ChangePeripheralModeAsync(p,ip,name).GetAwaiter().GetResult();Check(r.Succeeded,model+" "+ip+" "+name+" "+string.Join(";",r.Errors));p=r.Project!;
            }
            void Edit(ref Stm32OfficialProject p,Stm32OfficialAction a,bool success=true){
                var before=p.VerifiedIoc;var h=engine.Confirm(p,[a]);Check(h.Succeeded==success,model+" "+a.Kind+" "+a.Target+" "+a.Name+" "+string.Join(";",h.Errors));
                if(success)p=h.Project!;else Check(p.VerifiedIoc==before,"rejected transaction leaves original");
            }
            foreach(var (ip,mode) in new[]{("USART1","Asynchronous"),("SPI1","Full_Duplex_Master"),("I2C1","I2C")}){
                var p=Fresh();Mode(ref p,ip,mode);
                if(ip=="USART1")Edit(ref p,new(K.NvicEnable,ip+"_IRQn"));
                Edit(ref p,new(K.DmaAdd,ip+"_RX"));Edit(ref p,new(K.DmaAdd,ip+"_TX"));
                var v=Stm32IocDocument.Parse(p.VerifiedIoc);
                var rx=v["Dma."+ip+"_RX.0.Instance"];var tx=v["Dma."+ip+"_TX.1.Instance"];
                Check(rx!=tx&&v["Dma.RequestsNb"]=="2",model+" "+ip+" two distinct DMA channels/streams: "+rx+" "+tx);
                Check(v["Dma."+ip+"_RX.0.Direction"]=="DMA_PERIPH_TO_MEMORY"&&v["Dma."+ip+"_TX.1.Direction"]=="DMA_MEMORY_TO_PERIPH",model+" "+ip+" exact direction");
                Check(v.ContainsKey("NVIC."+rx+"_IRQn")&&v.ContainsKey("NVIC."+tx+"_IRQn"),"DMA interrupts match assigned routes");
                if(ip=="USART1"&&model.Contains("F407"))Check(rx=="DMA2_Stream2"&&tx=="DMA2_Stream7","F407 fixed stream/hidden channel encoding");
                if(ip=="USART1"&&model.Contains("F103"))Check(rx=="DMA1_Channel5"&&tx=="DMA1_Channel4","F103 fixed channels");
                if(ip=="USART1"&&model.Contains("G474"))Check(rx=="DMA1_Channel1"&&tx=="DMA1_Channel2"&&v["Dma.USART1_RX.0.SyncSignalID"]=="NONE"&&!v.ContainsKey("Dma.USART1_RX.0.RequestGeneratorInstance"),"G474 DMAMUX programmable channels with official saved parameter set");
                Edit(ref p,new(K.DmaParameter,ip+"_RX","Priority","DMA_PRIORITY_HIGH"));
                if(ip=="SPI1"){
                    // Changing word width must not leave a byte DMA route configured as though still 8-bit.
                    var spi=db.LoadProfile(d.Peripherals.First(x=>x.Instance==ip));
                    if(spi.Parameters.Where(x=>x.Name=="DataSize").SelectMany(x=>x.Choices).Any(c=>c.Value=="SPI_DATASIZE_16BIT"))
                        Edit(ref p,new(K.IpParameter,ip,"DataSize","SPI_DATASIZE_16BIT"),false);
                }
                var view=Stm32NativeAuxiliary.DescribeDma(db,d,Stm32IocDocument.Parse(p.VerifiedIoc),ip+"_RX");
                Check(view.Allocated&&view.Fields.Any(f=>f.Name=="Priority"&&f.Value=="DMA_PRIORITY_HIGH"&&f.Choices.Count>1)&&!view.Lanes.Contains(tx),model+" typed view uses the same conflict-safe route and field constraints");
                if(ip=="USART1"&&(model.Contains("G474")||model.Contains("H723"))){
                    var uncertain=new Dictionary<string,string>(Stm32IocDocument.Parse(p.VerifiedIoc));
                    uncertain["Dma.USART1_TX.1.EventEnable"]="ENABLE";
                    var original=new Dictionary<string,string>(uncertain);
                    Check(Stm32NativeAuxiliary.TryApply(db,d,uncertain,new(K.DmaDelete,"USART1_RX"),out var msg)&&msg!=null&&uncertain.Count==original.Count&&original.All(k=>uncertain.GetValueOrDefault(k.Key)==k.Value),"existing DMAMUX event dependency blocks deleting an otherwise routable lane");
                    Check(!Stm32NativeAuxiliary.DescribeDma(db,d,uncertain,"USART1_RX").CanDelete,"same dependency prevents unsafe Delete UI");
                }
                Edit(ref p,new(K.DmaFlow,ip+"_RX",tx),false);
                Edit(ref p,new(K.DmaDelete,ip+"_RX"));
                v=Stm32IocDocument.Parse(p.VerifiedIoc);Check(v["Dma.Request0"]==ip+"_TX"&&v["Dma."+ip+"_TX.0.Instance"]==tx&&!v.ContainsKey("NVIC."+rx+"_IRQn"),"delete compacts real IOC without losing other TX path");
            }
        }
    }
}
