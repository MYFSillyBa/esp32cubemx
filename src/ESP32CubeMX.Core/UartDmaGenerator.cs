using System.Text;

namespace ESP32CubeMX.Core;

internal static class UartDmaGenerator
{
    public static void Header(PeripheralConfig config,ISet<string> includes,List<string> declarations)
    {
        int mode=ConfigValidator.Number(config,"DmaMode",0);
        if(mode==0)return;
        string id=config.Instance.ToLowerInvariant();
        includes.Add("driver/uhci.h");
        declarations.Add($"extern uhci_controller_handle_t mx_{id}_dma;");
        if((mode&1)!=0)
        {
            declarations.Add($"esp_err_t mx_{id}_dma_transmit(uint8_t *buffer, size_t size);");
            declarations.Add($"bool esp32mx_{id}_dma_tx_done(uhci_controller_handle_t controller, const uhci_tx_done_event_data_t *event, void *context);");
        }
        if((mode&2)!=0)
        {
            declarations.Add($"esp_err_t mx_{id}_dma_receive(uint8_t *buffer, size_t size);");
            declarations.Add($"bool esp32mx_{id}_dma_rx_event(uhci_controller_handle_t controller, const uhci_rx_event_data_t *event, void *context);");
        }
    }

    public static void Render(PeripheralConfig config,int uart,ISet<string> includes,StringBuilder declarations,Action<string> add)
    {
        int N(string key,int fallback)=>ConfigValidator.Number(config,key,fallback);
        int mode=N("DmaMode",0);
        string id=config.Instance.ToLowerInvariant();
        includes.Add("driver/uhci.h");
        declarations.AppendLine($"uhci_controller_handle_t mx_{id}_dma;");
        var callbacks=new List<string>();
        if((mode&1)!=0)
        {
            declarations.AppendLine($"/* DMA TX completion (ISR) / DMA 发送完成回调（中断上下文）。 */");
            declarations.AppendLine($"__attribute__((weak)) bool esp32mx_{id}_dma_tx_done(uhci_controller_handle_t controller, const uhci_tx_done_event_data_t *event, void *context) {{ (void)controller; (void)event; (void)context; return false; }}");
            declarations.AppendLine($"esp_err_t mx_{id}_dma_transmit(uint8_t *buffer, size_t size) {{ return uhci_transmit(mx_{id}_dma, buffer, size); }}");
            callbacks.Add($".on_tx_trans_done = esp32mx_{id}_dma_tx_done");
        }
        if((mode&2)!=0)
        {
            declarations.AppendLine($"/* DMA RX event (ISR) / DMA 接收事件回调（中断上下文）。 */");
            declarations.AppendLine($"__attribute__((weak)) bool esp32mx_{id}_dma_rx_event(uhci_controller_handle_t controller, const uhci_rx_event_data_t *event, void *context) {{ (void)controller; (void)event; (void)context; return false; }}");
            declarations.AppendLine($"esp_err_t mx_{id}_dma_receive(uint8_t *buffer, size_t size) {{ return uhci_receive(mx_{id}_dma, buffer, size); }}");
            callbacks.Add($".on_rx_trans_event = esp32mx_{id}_dma_rx_event");
        }
        string endFlag=N("DmaRxEnd",0) switch{1=>"rx_brk_eof",2=>"length_eof",_=>"idle_eof"};
        add($"uhci_controller_config_t {id}_dma_cfg = {{ .uart_port = UART_NUM_{uart}, .tx_trans_queue_depth = {N("DmaTxQueueDepth",4)}, .max_transmit_size = {N("DmaMaxTransmit",4096)}, .max_receive_internal_mem = {N("DmaReceiveMemory",8192)}, .dma_burst_size = {N("DmaBurstSize",32)}, .max_packet_receive = {N("DmaRxPacketSize",256)}, .rx_eof_flags.{endFlag} = 1 }};");
        add($"ESP_ERROR_CHECK(uhci_new_controller(&{id}_dma_cfg, &mx_{id}_dma));");
        add($"uhci_event_callbacks_t {id}_dma_cbs = {{ {string.Join(", ",callbacks)} }};");
        add($"ESP_ERROR_CHECK(uhci_register_event_callbacks(mx_{id}_dma, &{id}_dma_cbs, NULL));");
    }
}
