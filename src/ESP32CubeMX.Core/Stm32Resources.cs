using System.Text;

namespace ESP32CubeMX.Core;

public sealed record Stm32DmaRoute(string Peripheral,string Direction,int Controller,int Stream,int Channel,int Priority)
{
    public string Instance=>$"DMA{Controller}_Stream{Stream}";
    public string Handle=>$"dma_{Peripheral.ToLowerInvariant()}_{Direction.ToLowerInvariant()}";
}
public sealed record Stm32TaskMigration(string Name,int Priority,int StackWords,int PeriodMs,int DeadlineMs,int ExecutionUs,int BlockingUs,int JitterUs,long? ResponseUs,string State);

public static class Stm32Resources
{
    // RM0090 Rev 21 tables 43/44; only requests present on STM32F407.
    private static readonly Dictionary<string,(int Dma,int Channel,int[] Streams)> Requests=new()
    {
        ["USART1_RX"]=(2,4,[2,5]),["USART1_TX"]=(2,4,[7]),
        ["USART2_RX"]=(1,4,[5]),["USART2_TX"]=(1,4,[6]),
        ["USART3_RX"]=(1,4,[1]),["USART3_TX"]=(1,4,[3]),
        ["USART3_TX_ALT"]=(1,7,[4]),
        ["SPI1_RX"]=(2,3,[0,2]),["SPI1_TX"]=(2,3,[3,5]),
        ["SPI2_RX"]=(1,0,[3]),["SPI2_TX"]=(1,0,[4]),
        ["SPI3_RX"]=(1,0,[0,2]),["SPI3_TX"]=(1,0,[5,7]),
        ["I2C1_RX"]=(1,1,[0,5]),["I2C1_TX"]=(1,1,[6,7]),
        ["I2C2_RX"]=(1,7,[2,3]),["I2C2_TX"]=(1,7,[7])
    };
    private static int N(Stm32BusMap bus,string key,int fallback=0)=>bus.Parameters.TryGetValue(key,out string? value)&&int.TryParse(value,out int n)?n:fallback;
    public static int IrqPriority(int espLevel)=>espLevel>0?Math.Clamp(10-espLevel,5,14):8;
    public static IReadOnlyList<Stm32DmaRoute> Allocate(IReadOnlyList<Stm32BusMap> buses,List<MigrationMapping> mappings)
    {
        var requests=new List<(string Peripheral,string Direction,int Priority,Stm32DmaRoute[] Choices)>();
        foreach(var bus in buses)
        {
            int mode=bus.Kind=="UART"?N(bus,"DmaMode"):bus.Kind=="SPI"&&N(bus,"Dma",1)==1?3:0;
            foreach(string dir in new[]{"TX","RX"})
            {
                if((mode&(dir=="TX"?1:2))==0)continue;
                string name=bus.Target+"_"+dir;
                var choices=new List<Stm32DmaRoute>();
                foreach(var entry in Requests.Where(e=>e.Key==name||e.Key==name+"_ALT"))
                    choices.AddRange(entry.Value.Streams.Select(stream=>new Stm32DmaRoute(bus.Target,dir,entry.Value.Dma,stream,entry.Value.Channel,IrqPriority(N(bus,"InterruptPriority")))));
                requests.Add((bus.Target,dir,IrqPriority(N(bus,"InterruptPriority")),choices.ToArray()));
            }
        }
        var allocated=new Dictionary<(int,int),int>();var routes=new Dictionary<int,Stm32DmaRoute>();
        bool Match(int index,HashSet<(int,int)> visited)
        {
            foreach(var route in requests[index].Choices)
            {
                var key=(route.Controller,route.Stream);if(!visited.Add(key))continue;
                if(!allocated.TryGetValue(key,out int previous)||Match(previous,visited))
                {allocated[key]=index;routes[index]=route;return true;}
            }
            return false;
        }
        foreach(int i in Enumerable.Range(0,requests.Count).OrderBy(i=>requests[i].Choices.Length))Match(i,[]);
        for(int i=0;i<requests.Count;i++)
        {
            var request=requests[i];
            if(routes.TryGetValue(i,out var route))mappings.Add(new("DMA "+request.Peripheral+" "+request.Direction,"ESP-IDF 驱动分配",$"{route.Instance} / CH{route.Channel}","已迁移",$"NVIC 优先级 {route.Priority}；按 RM0090 请求表分配。"));
            else mappings.Add(new("DMA "+request.Peripheral+" "+request.Direction,"已启用","无空闲流","待处理","该请求无法分配独立 DMA Stream。"));
        }
        return routes.Values.OrderBy(r=>r.Controller).ThenBy(r=>r.Stream).ToArray();
    }

    public static IReadOnlyList<Stm32TaskMigration> Tasks(ProjectConfig source,List<MigrationMapping> mappings)
    {
        var tasks=source.Tasks.OrderByDescending(t=>t.Priority).ToArray();
        var results=new List<Stm32TaskMigration>();
        foreach(var t in tasks)
        {
            int execution=t.WorstExecutionUs<=0?0:(int)Math.Min(int.MaxValue,Math.Ceiling((double)t.WorstExecutionUs*source.CpuFrequencyMHz/84));
            int period=t.PeriodMs>0?t.PeriodMs:1000,deadline=t.DeadlineMs>0?t.DeadlineMs:period;
            long? response=null;
            string state="待测";
            var others=tasks.Where(x=>x.Name!=t.Name&&x.Priority>=t.Priority).ToArray();
            if(execution>0&&t.PeriodMs>0&&deadline<=period&&others.All(o=>o.PeriodMs>0&&o.WorstExecutionUs>0))
            {
                long baseline=(long)execution+t.BlockingUs+source.Verification.InterruptBudgetUs;
                long r=baseline;bool stable=false;
                for(int step=0;step<100;step++)
                {
                    long next=baseline;
                    foreach(var other in others)
                    {
                        long c=(long)Math.Ceiling((double)other.WorstExecutionUs*source.CpuFrequencyMHz/84);
                        long p=other.PeriodMs*1000L;
                        next+=((r+other.ReleaseJitterUs+p-1)/p)*c;
                        if(next>deadline*1000L+1)break;
                    }
                    if(next==r){stable=true;break;}
                    if(next>deadline*1000L){r=next;break;}
                    r=next;
                }
                response=r;state=stable&&r<=deadline*1000L?"估算可调度":"可能超期";
            }
            results.Add(new(t.Name,Math.Clamp(t.Priority,1,24),(t.StackSize+3)/4,period,deadline,execution,t.BlockingUs,t.ReleaseJitterUs,response,state));
            mappings.Add(new("RTOS "+t.Name,$"Core {t.Core} / {t.StackSize} B / {t.WorstExecutionUs} μs",$"单核 / {(t.StackSize+3)/4} words / {execution} μs","重新配置",$"{state}，R={response?.ToString()??"待测"} μs；生成标准 FreeRTOS ARM_CM4F 任务。"));
        }
        if(results.Sum(t=>(long)t.StackWords*4+512)>80000)mappings.Add(new("FreeRTOS heap","源任务栈","超过目标预留 RAM","待处理","需要减少目标任务栈或任务数量。"));
        return results;
    }

    public static void RenderDma(Stm32MigrationResult plan,StringBuilder declarations,StringBuilder init)
    {
        foreach(int controller in plan.DmaRoutes.Select(r=>r.Controller).Distinct())init.AppendLine($"    __HAL_RCC_DMA{controller}_CLK_ENABLE();");
        foreach(var route in plan.DmaRoutes)
        {
            string bus="mx_"+route.Peripheral.ToLowerInvariant(),handle=route.Handle;
            string direction=route.Direction=="RX"?"DMA_PERIPH_TO_MEMORY":"DMA_MEMORY_TO_PERIPH";
            declarations.AppendLine($"DMA_HandleTypeDef {handle};\nvoid {route.Instance}_IRQHandler(void) {{ HAL_DMA_IRQHandler(&{handle}); }}");
            init.AppendLine($"    {handle}.Instance = {route.Instance};");
            init.AppendLine($"    {handle}.Init = (DMA_InitTypeDef){{.Channel=DMA_CHANNEL_{route.Channel},.Direction={direction},.PeriphInc=DMA_PINC_DISABLE,.MemInc=DMA_MINC_ENABLE,.PeriphDataAlignment=DMA_PDATAALIGN_BYTE,.MemDataAlignment=DMA_MDATAALIGN_BYTE,.Mode=DMA_NORMAL,.Priority=DMA_PRIORITY_MEDIUM,.FIFOMode=DMA_FIFOMODE_DISABLE}};");
            init.AppendLine($"    if (HAL_DMA_Init(&{handle}) != HAL_OK) Error_Handler(); __HAL_LINKDMA(&{bus}, hdma{route.Direction.ToLowerInvariant()}, {handle});");
            init.AppendLine($"    HAL_NVIC_SetPriority({route.Instance}_IRQn, {route.Priority}, 0); HAL_NVIC_EnableIRQ({route.Instance}_IRQn);");
        }
        foreach(var bus in plan.Buses.Where(b=>b.Kind is "UART" or "SPI" or "I2C"))
        {
            if(N(bus,"InterruptPriority")==0&&!plan.DmaRoutes.Any(r=>r.Peripheral==bus.Target))continue;
            string name=bus.Target,id="mx_"+name.ToLowerInvariant(),p=IrqPriority(N(bus,"InterruptPriority")).ToString();
            if(bus.Kind=="I2C")
            {
                declarations.AppendLine($"void {name}_EV_IRQHandler(void) {{ HAL_I2C_EV_IRQHandler(&{id}); }}\nvoid {name}_ER_IRQHandler(void) {{ HAL_I2C_ER_IRQHandler(&{id}); }}");
                init.AppendLine($"    HAL_NVIC_SetPriority({name}_EV_IRQn, {p}, 0); HAL_NVIC_EnableIRQ({name}_EV_IRQn); HAL_NVIC_SetPriority({name}_ER_IRQn, {p}, 0); HAL_NVIC_EnableIRQ({name}_ER_IRQn);");
            }
            else
            {
                declarations.AppendLine($"void {name}_IRQHandler(void) {{ HAL_{bus.Kind}_IRQHandler(&{id}); }}");
                init.AppendLine($"    HAL_NVIC_SetPriority({name}_IRQn, {p}, 0); HAL_NVIC_EnableIRQ({name}_IRQn);");
            }
        }
    }
}
