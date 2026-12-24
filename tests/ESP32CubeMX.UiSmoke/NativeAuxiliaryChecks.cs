using ESP32CubeMX.Core;
using K=ESP32CubeMX.Core.Stm32OfficialActionKind;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeAux(Stm32OfficialDatabase db)
    {
        foreach(var model in new[]{"STM32F103C8Tx","STM32H723VGTx"}){
            bool f1=model.Contains("F103");var d=db.LoadDevice(db.Entries.First(e=>e.ReferenceName==model));
            var uart="USART1";var rx=f1?"PA10":"PB7";var tx=f1?"PA9":"PB6";
            var v=new Dictionary<string,string>{["Mcu.IPNb"]="2",["Mcu.IP0"]="USART1",["Mcu.IP1"]="NVIC",["Mcu.PinsNb"]="2",["Mcu.Pin0"]=rx,["Mcu.Pin1"]=tx,[rx+".Signal"]="USART1_RX",[tx+".Signal"]="USART1_TX",[rx+".Mode"]="Asynchronous",[tx+".Mode"]="Asynchronous",["NVIC.ForceEnableDMAVector"]="true",["NVIC.PriorityGroup"]="NVIC_PRIORITYGROUP_4",["NVIC.HardFault_IRQn"]=f1?"true:0:0:false:false:true:false:false":"true:0:0:false:false:true:false:false:false",["Unrelated.Custom"]="keep"};
            void Run(Stm32OfficialAction action,bool ok=true){
                var prev=new Dictionary<string,string>(v);
                bool handled=Stm32NativeAuxiliary.TryApply(db,d,v,action,out var why);
                Check(handled&&(ok?why is null:why is not null),$"{model}: {action.Kind}/{action.Target}/{action.Name}: {(ok?"accept":"reject")}: {why}");
                if(!ok)Check(v.Count==prev.Count&&prev.All(kv=>v.GetValueOrDefault(kv.Key)==kv.Value),"rejection left full input unchanged");
            }
            Run(new(K.DmaAdd,"USART2_RX"),false);Run(new(K.DmaAdd,"USART1_RX"));Run(new(K.DmaAdd,"USART1_TX"));
            var lane=f1?"DMA1_Channel5":"DMA1_Stream0";var laneTx=f1?"DMA1_Channel4":"DMA1_Stream1";
            Check(v["Dma.USART1_RX.0.Instance"]==lane&&v["Dma.USART1_TX.1.Instance"]==laneTx&&v["Dma.RequestsNb"]=="2","real XML UART directions use two legal distinct lanes");
            Check(v["Dma.USART1_RX.0.Direction"]=="DMA_PERIPH_TO_MEMORY"&&v["Dma.USART1_TX.1.Direction"]=="DMA_MEMORY_TO_PERIPH"&&v["Dma.USART1_RX.0.MemInc"]=="DMA_MINC_ENABLE","UART RX and TX restriction, byte alignment & increment reflected in generated IOC");
            string baseKeys="Instance,Direction,PeriphInc,MemInc,PeriphDataAlignment,MemDataAlignment,Mode,Priority";
            Check(v["Dma.USART1_RX.0.RequestParameters"]==baseKeys+(f1?"":",FIFOMode,SignalID,Polarity,RequestNumber,SyncSignalID,SyncPolarity,SyncEnable,EventEnable,SyncRequestNumber"),"persisted parameter list matches reference architecture");
            Check(v.ContainsKey("NVIC."+lane+"_IRQn")&&v["Mcu.IP2"]=="DMA"&&v["Mcu.IPNb"]=="3","auto IRQ registered along with DMA only once");
            Run(new(K.DmaParameter,"USART1_RX","Priority","DMA_PRIORITY_HIGH"));Run(new(K.DmaParameter,"USART1_RX","PeriphInc","DMA_PINC_ENABLE"),false);
            Run(new(K.DmaParameter,"USART1_RX","Priority","DMA_PRIORITY_LOW","OTHER"),false);Run(new(K.DmaFlow,"USART1_RX",laneTx),false);
            Run(new(K.NvicDisable,lane+"_IRQn"),false);Run(new(K.NvicPriority,lane+"_IRQn","","16"),false);Run(new(K.NvicPriority,lane+"_IRQn","","3"));
            Run(new(K.DmaDelete,"USART1_RX"),false);Run(new(K.NvicPriority,lane+"_IRQn","","0"));Run(new(K.DmaDelete,"USART1_RX"));
            Check(v["Dma.Request0"]=="USART1_TX"&&v["Dma.USART1_TX.0.Instance"]==laneTx&&v["Dma.RequestsNb"]=="1"&&!v.ContainsKey("Dma.Request1")&&!v.ContainsKey("NVIC."+lane+"_IRQn")&&v["Unrelated.Custom"]=="keep","delete reindexes later records preserving independent settings");
            v["NVIC.USART1_IRQn"]=f1?"true:0:0:false:false:true:true:true":"true:0:0:false:false:true:true:true:true";
            Run(new(K.NvicPriority,uart+"_IRQn","","6"));Run(new(K.NvicSubpriority,uart+"_IRQn","","2"),false);
            Run(new(K.NvicPriorityGroup,"NVIC_PRIORITYGROUP_0"),false);Run(new(K.NvicDisable,"USART2_IRQn"),false);
            Run(new(K.NvicDisable,uart+"_IRQn"));Check(v["NVIC.USART1_IRQn"].StartsWith("false:6:0:false:false:true:true:true"),"flags retained on existing peripheral IRQ");
            if(!f1){
                v["Mcu.IP3"]="FDCAN1";v["Mcu.IPNb"]="4";v["Mcu.Pin2"]="PD0";v["Mcu.PinsNb"]="3";v["PD0.Signal"]="FDCAN1_RX";v["PD0.Mode"]="FDCAN_Activate";
                Run(new(K.NvicEnable,"FDCAN1_IT0_IRQn"));Check(v["NVIC.FDCAN1_IT0_IRQn"]=="true:0:0:false:false:true:true:true:true","H72 external FDCAN vector uses recorded HAL layout, not DMA flags");
                Run(new(K.IpParameter,"FDCAN1","FrameFormat","FDCAN_FRAME_FD_BRS"));Check(v["FDCAN1.FrameFormat"]=="FDCAN_FRAME_FD_BRS"&&v["FDCAN1.IPParameters"]=="FrameFormat","mode-scoped parameter writes real IOC identifiers");Run(new(K.IpParameter,"FDCAN1","FrameFormat","BOGUS"),false);
                Run(new(K.DmaFlow,"USART1_TX","DMA2_Stream5"));Check(v["Dma.USART1_TX.0.Instance"]=="DMA2_Stream5"&&!v.ContainsKey("NVIC.DMA1_Stream1_IRQn")&&v.ContainsKey("NVIC.DMA2_Stream5_IRQn"),"H7 DMAMUX move transfers exactly the automatic vector");
            }
        }
    }
}
