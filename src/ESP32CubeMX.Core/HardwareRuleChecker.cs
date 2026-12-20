namespace ESP32CubeMX.Core;

public static class HardwareRuleChecker
{
    public static IEnumerable<Diagnostic> Validate(ProjectConfig project)
    {
        var hardware=HardwareDatabase.Get(project.Target);
        var peripherals=ConfigValidator.EffectivePeripherals(project);
        foreach(var p in peripherals)
        {
            int N(string key,int fallback)=>ConfigValidator.Number(p,key,fallback);
            if(p.Kind=="UART" && N("DmaMode",0)==0)
            {
                int fifo=hardware.Count("UART_FIFO_LEN"),tx=N("TxBuffer",0),rx=N("RxBuffer",1024);
                if(fifo>0&&(rx<=fifo||tx>0&&tx<=fifo))yield return new("错误",$"{p.Instance} 串口缓冲区小于等于硬件 FIFO ({fifo} B)。","DMA / 缓冲",$"RX 和非零 TX 缓冲区必须大于 {fifo} B。TX 可设为 0。");
            }
            if(p.Kind=="SPI"&&N("Dma",1)==0)
            {
                int max=hardware.Count("SPI_MAXIMUM_BUFFER_SIZE");
                if(max>0&&N("TransferSize",4096)>max)yield return new("错误",$"{p.Instance} 未启用 DMA，最大事务超过硬件缓冲区 {max} B。","DMA / 缓冲",$"启用 DMA 或将最大传输设为 {max} B 以内。");
            }
            if(p.Kind=="LEDC")
            {
                int timers=hardware.Count("LEDC_TIMER_NUM");
                if(timers>0&&p.Instance.StartsWith("LEDC")&&int.TryParse(p.Instance[4..],out _)&&ConfigValidator.LedcTimer(p)>=timers)yield return new("错误",$"{p.Instance} 选择的 LEDC 定时器不存在。","定时器资源",$"请选择 0–{timers-1} 号定时器。");
            }
        }
        var rmt=peripherals.Where(p=>p.Kind is "RMTTX" or "RMTRX").ToArray();
        int groups=hardware.Count("RMT_GROUPS");
        if(groups>0)
        {
            foreach(var type in rmt.GroupBy(p=>p.Kind))
            {
                int used=type.Count(p=>ConfigValidator.Number(p,"Dma",0)==1);
                if(used>groups)yield return new("错误",$"{type.Key} 请求 {used} 个 DMA 通道，每组仅最后一个方向通道支持 DMA。","DMA / RMT",$"最多启用 {groups} 个同方向 RMT DMA 通道。");
            }
            if(groups==1&&rmt.Select(p=>ConfigValidator.Number(p,"InterruptPriority",0)).Where(v=>v>0).Distinct().Count()>1)
                yield return new("错误","同一 RMT 硬件组的中断优先级冲突。","中断资源","所有 RMT 通道使用相同的非零优先级，或选择自动。");
            if(groups==1&&rmt.Select(p=>p.ClockSource).Where(v=>v.Length>0&&v!="RMT_CLK_SRC_DEFAULT").Distinct().Count()>1)
                yield return new("错误","同一 RMT 硬件组选择了不同的时钟源。","时钟资源","选择相同的时钟源，或使用默认时钟。 ");
        }
        var demand=ResourceAllocation.GdmaDemand(project);
        if(demand.MaximumPairs>0&&(demand.Tx>demand.MaximumPairs||demand.Rx>demand.MaximumPairs))
            yield return new("错误",$"已知 GDMA 请求 TX {demand.Tx} / RX {demand.Rx}，超过硬件上限 {demand.MaximumPairs} 对。","DMA / GDMA","减少同时启用的 DMA 外设。实际通道由驱动分配，其他驱动也可能消耗通道。");
    }
}
