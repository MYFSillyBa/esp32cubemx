using System.Text;

namespace ESP32CubeMX.Core;

internal static class AdvancedPeripheralGenerator
{
    private sealed record Binding(string Header,string Handle,string Component);
    private static readonly Dictionary<string,Binding> Bindings = new()
    {
        ["DAC"]=new("driver/dac_oneshot.h","dac_oneshot_handle_t","esp_driver_dac"),
        ["Temperature"]=new("driver/temperature_sensor.h","temperature_sensor_handle_t","esp_driver_tsens"),
        ["PCNT"]=new("driver/pulse_cnt.h","pcnt_unit_handle_t","esp_driver_pcnt"),
        ["RMTTX"]=new("driver/rmt_tx.h","rmt_channel_handle_t","esp_driver_rmt"),
        ["RMTRX"]=new("driver/rmt_rx.h","rmt_channel_handle_t","esp_driver_rmt"),
        ["MCPWM"]=new("driver/mcpwm_prelude.h","mcpwm_timer_handle_t","esp_driver_mcpwm"),
        ["SDM"]=new("driver/sdm.h","sdm_channel_handle_t","esp_driver_sdm"),
        ["I2S"]=new("driver/i2s_std.h","i2s_chan_handle_t","esp_driver_i2s"),
        ["EspTimer"]=new("esp_timer.h","esp_timer_handle_t","esp_timer"),
        ["TWAI"]=new("esp_twai_onchip.h","twai_node_handle_t","esp_driver_twai"),
        ["USBSerialJTAG"]=new("driver/usb_serial_jtag.h","","esp_driver_usb_serial_jtag"),
        ["USB"]=new("usb/usb_host.h","","usb"),
        ["SDMMC"]=new("sdmmc_cmd.h","","esp_driver_sdmmc"),
        ["Touch"]=new("driver/touch_sens.h","touch_sensor_handle_t","esp_driver_touch_sens"),
        ["PARLIO"]=new("driver/parlio_tx.h","parlio_tx_unit_handle_t","esp_driver_parlio"),
        ["ETM"]=new("esp_etm.h","esp_etm_channel_handle_t","esp_hw_support"),
        ["PPA"]=new("driver/ppa.h","ppa_client_handle_t","esp_driver_ppa"),
        ["JpegDecode"]=new("driver/jpeg_decode.h","jpeg_decoder_handle_t","esp_driver_jpeg"),
        ["JpegEncode"]=new("driver/jpeg_encode.h","jpeg_encoder_handle_t","esp_driver_jpeg"),
        ["LCD"]=new("esp_lcd_panel_rgb.h","esp_lcd_panel_handle_t","esp_lcd"),
        ["IEEE802154"]=new("esp_ieee802154.h","","ieee802154"),
        ["AnalogComparator"]=new("driver/ana_cmpr.h","ana_cmpr_handle_t","esp_driver_ana_cmpr"),
        ["SDIO"]=new("driver/sdio_slave.h","","esp_driver_sdio"),
        ["Ethernet"]=new("esp_eth.h","esp_eth_handle_t","esp_eth"),
        ["Camera"]=new("esp_cam_ctlr_dvp.h","esp_cam_ctlr_handle_t","esp_driver_cam"),
        ["MIPI_CSI"]=new("esp_cam_ctlr_csi.h","esp_cam_ctlr_handle_t","esp_driver_cam"),
        ["MIPI_DSI"]=new("esp_lcd_mipi_dsi.h","esp_lcd_dsi_bus_handle_t","esp_lcd"),
        ["ISP"]=new("driver/isp_core.h","isp_proc_handle_t","esp_driver_isp"),
        ["Thread"]=new("esp_openthread.h","","openthread"),
        ["Zigbee"]=new("esp_zigbee_core.h","","esp-zigbee-lib"),
        ["H264"]=new("esp_h264_enc_single_hw.h","","esp_h264"),
        ["USBDevice"]=new("tinyusb.h","","esp_tinyusb"),
        ["LP_UART"]=new("lp_core_uart.h","","ulp"),
        ["LP_I2C"]=new("lp_core_i2c.h","","ulp")
    };

    public static string? Component(string kind, IdfVersionProfile profile) => Bindings.TryGetValue(kind,out var binding)
        ? (profile.UsesGranularDriverComponents || binding.Component is "esp_timer" or "usb" or "esp_hw_support" or "ieee802154" or "esp_eth" or "openthread" or "esp-zigbee-lib" ? binding.Component : "driver") : null;

    public static void Header(PeripheralConfig p, ISet<string> includes, List<string> declarations)
    {
        if(!Bindings.TryGetValue(p.Kind,out var binding))return;
        includes.Add(binding.Header);
        if(binding.Handle.Length>0)declarations.Add($"extern {binding.Handle} mx_{p.Instance.ToLowerInvariant()};");
        if(p.Kind=="SDMMC")declarations.Add($"esp_err_t mx_{p.Instance.ToLowerInvariant()}_init_card(sdmmc_card_t *card);");
        if(p.Kind=="H264")declarations.Add($"extern esp_h264_enc_t *mx_{p.Instance.ToLowerInvariant()};");
    }

    public static void Render(ProjectConfig project, PeripheralConfig p, int index, IdfVersionProfile profile,ISet<string> includes, StringBuilder declarations, Action<string> add)
    {
        if(!Bindings.TryGetValue(p.Kind,out var binding))throw new InvalidOperationException($"{p.Instance} 无代码生成适配。");
        string id=p.Instance.ToLowerInvariant(), handle="mx_"+id;
        int N(string key,int fallback)=>ConfigValidator.Number(p,key,fallback);
        int Pin(string signal)=>project.Pins.FirstOrDefault(a=>a.Function==p.Instance+"_"+signal)?.Pin??-1;
        string Clock(string fallback)=>ClockCatalog.Resolve(project,p,fallback);
        includes.Add(binding.Header);
        if(binding.Handle.Length>0)declarations.AppendLine($"{binding.Handle} {handle};");
        switch(p.Kind)
        {
            case "DAC":
                add($"dac_oneshot_config_t {id}_cfg = {{ .chan_id = DAC_CHAN_{index-1} }};");
                add($"ESP_ERROR_CHECK(dac_oneshot_new_channel(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(dac_oneshot_output_voltage({handle}, {N("Value",0)}));");
                break;
            case "Temperature":
                add($"temperature_sensor_config_t {id}_cfg = TEMPERATURE_SENSOR_CONFIG_DEFAULT({N("Minimum",-10)}, {N("Maximum",80)});");
                if(p.ClockSource.Length>0)add($"{id}_cfg.clk_src = {ClockCatalog.Resolve(project,p,"TEMPERATURE_SENSOR_CLK_SRC_DEFAULT")};");
                add($"ESP_ERROR_CHECK(temperature_sensor_install(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(temperature_sensor_enable({handle}));");
                break;
            case "PCNT":
                add($"pcnt_unit_config_t {id}_cfg = {{ .low_limit = {N("LowLimit",-1000)}, .high_limit = {N("HighLimit",1000)}{(N("InterruptPriority",0)>0?$", .intr_priority = {N("InterruptPriority",0)}":"")} }};");
                add($"ESP_ERROR_CHECK(pcnt_new_unit(&{id}_cfg, &{handle}));");
                declarations.AppendLine($"static pcnt_channel_handle_t {id}_channel;");
                add($"pcnt_chan_config_t {id}_io = {{ .edge_gpio_num = {Pin("EDGE")}, .level_gpio_num = {Pin("LEVEL")} }};");
                add($"ESP_ERROR_CHECK(pcnt_new_channel({handle}, &{id}_io, &{id}_channel));");
                if(N("Quadrature",0)==1)
                {
                    declarations.AppendLine($"static pcnt_channel_handle_t {id}_channel_b;");
                    add($"pcnt_chan_config_t {id}_io_b = {{ .edge_gpio_num = {Pin("LEVEL")}, .level_gpio_num = {Pin("EDGE")} }}; ESP_ERROR_CHECK(pcnt_new_channel({handle}, &{id}_io_b, &{id}_channel_b));");
                    add($"ESP_ERROR_CHECK(pcnt_channel_set_edge_action({id}_channel, PCNT_CHANNEL_EDGE_ACTION_DECREASE, PCNT_CHANNEL_EDGE_ACTION_INCREASE));");
                    add($"ESP_ERROR_CHECK(pcnt_channel_set_level_action({id}_channel, PCNT_CHANNEL_LEVEL_ACTION_KEEP, PCNT_CHANNEL_LEVEL_ACTION_INVERSE));");
                    add($"ESP_ERROR_CHECK(pcnt_channel_set_edge_action({id}_channel_b, PCNT_CHANNEL_EDGE_ACTION_INCREASE, PCNT_CHANNEL_EDGE_ACTION_DECREASE));");
                    add($"ESP_ERROR_CHECK(pcnt_channel_set_level_action({id}_channel_b, PCNT_CHANNEL_LEVEL_ACTION_KEEP, PCNT_CHANNEL_LEVEL_ACTION_INVERSE));");
                }
                else {add($"ESP_ERROR_CHECK(pcnt_channel_set_edge_action({id}_channel, PCNT_CHANNEL_EDGE_ACTION_INCREASE, PCNT_CHANNEL_EDGE_ACTION_HOLD));");add($"ESP_ERROR_CHECK(pcnt_channel_set_level_action({id}_channel, PCNT_CHANNEL_LEVEL_ACTION_KEEP, PCNT_CHANNEL_LEVEL_ACTION_KEEP));");}
                if(N("FilterNs",0)>0)
                {
                    add($"pcnt_glitch_filter_config_t {id}_filter = {{ .max_glitch_ns = {N("FilterNs",0)} }};");
                    add($"ESP_ERROR_CHECK(pcnt_unit_set_glitch_filter({handle}, &{id}_filter));");
                }
                add($"ESP_ERROR_CHECK(pcnt_unit_enable({handle}));");
                add($"ESP_ERROR_CHECK(pcnt_unit_clear_count({handle}));");
                add($"ESP_ERROR_CHECK(pcnt_unit_start({handle}));");
                break;
            case "RMTTX":
            case "RMTRX":
                bool tx=p.Kind=="RMTTX";
                string mode=tx?"tx":"rx";
                int words=N("MemorySymbols",0)>0?N("MemorySymbols",0):HardwareDatabase.Get(project.Target).Count("RMT_MEM_WORDS_PER_CHANNEL");
                if(words<=0)throw new InvalidOperationException("RMT 内存块长度资料缺失。");
                int rmtPriority=N("InterruptPriority",0);
                string rmtClock=Clock("RMT_CLK_SRC_DEFAULT");
                if(HardwareDatabase.Get(project.Target).Count("RMT_GROUPS")==1)
                {
                    var group=ConfigValidator.EffectivePeripherals(project).Where(x=>x.Kind is "RMTTX" or "RMTRX");
                    if(rmtPriority==0)rmtPriority=group.Select(x=>ConfigValidator.Number(x,"InterruptPriority",0)).FirstOrDefault(x=>x>0);
                    if(rmtClock=="RMT_CLK_SRC_DEFAULT")rmtClock=group.Select(x=>x.ClockSource).FirstOrDefault(c=>c.Length>0&&c!="RMT_CLK_SRC_DEFAULT")??rmtClock;
                }
                add($"rmt_{mode}_channel_config_t {id}_cfg = {{ .gpio_num = {Pin(tx?"OUT":"IN")}, .clk_src = {rmtClock}, .resolution_hz = {N("ResolutionHz",1000000)}, .mem_block_symbols = {words}, {(tx?$".trans_queue_depth = {N("QueueSize",4)}, ":"")}.intr_priority = {rmtPriority}, .flags.invert_{(tx?"out":"in")} = {N("Invert",0)}, .flags.with_dma = {N("Dma",0)} }};");
                add($"ESP_ERROR_CHECK(rmt_new_{mode}_channel(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(rmt_enable({handle}));");
                break;
            case "MCPWM":
                int ticks=1000000/N("FrequencyHz",1000);
                add($"mcpwm_timer_config_t {id}_cfg = {{ .group_id = {index}, .clk_src = {Clock("MCPWM_TIMER_CLK_SRC_DEFAULT")}, .resolution_hz = 1000000, .period_ticks = {ticks}, .count_mode = MCPWM_TIMER_COUNT_MODE_UP }};");
                add($"ESP_ERROR_CHECK(mcpwm_new_timer(&{id}_cfg, &{handle}));");
                add($"mcpwm_oper_handle_t {id}_op; mcpwm_operator_config_t {id}_op_cfg = {{ .group_id = {index} }};");
                add($"ESP_ERROR_CHECK(mcpwm_new_operator(&{id}_op_cfg, &{id}_op));");
                add($"ESP_ERROR_CHECK(mcpwm_operator_connect_timer({id}_op, {handle}));");
                add($"mcpwm_cmpr_handle_t {id}_cmp; mcpwm_comparator_config_t {id}_cmp_cfg = {{ .flags.update_cmp_on_tez = true }};");
                add($"ESP_ERROR_CHECK(mcpwm_new_comparator({id}_op, &{id}_cmp_cfg, &{id}_cmp));");
                add($"ESP_ERROR_CHECK(mcpwm_comparator_set_compare_value({id}_cmp, {Math.Clamp(ticks*N("DutyPercent",50)/100,1,ticks-1)}));");
                add($"mcpwm_gen_handle_t {id}_gen; mcpwm_generator_config_t {id}_gen_cfg = {{ .gen_gpio_num = {Pin("PWM")} }};");
                add($"ESP_ERROR_CHECK(mcpwm_new_generator({id}_op, &{id}_gen_cfg, &{id}_gen));");
                add($"ESP_ERROR_CHECK(mcpwm_generator_set_action_on_timer_event({id}_gen, MCPWM_GEN_TIMER_EVENT_ACTION(MCPWM_TIMER_DIRECTION_UP, MCPWM_TIMER_EVENT_EMPTY, MCPWM_GEN_ACTION_HIGH))); ");
                add($"ESP_ERROR_CHECK(mcpwm_generator_set_action_on_compare_event({id}_gen, MCPWM_GEN_COMPARE_EVENT_ACTION(MCPWM_TIMER_DIRECTION_UP, {id}_cmp, MCPWM_GEN_ACTION_LOW))); ");
                if(N("Complementary",0)==1)
                {
                    add($"mcpwm_gen_handle_t {id}_gen_b; mcpwm_generator_config_t {id}_gen_b_cfg = {{ .gen_gpio_num = {Pin("PWM_B")} }};");
                    add($"ESP_ERROR_CHECK(mcpwm_new_generator({id}_op, &{id}_gen_b_cfg, &{id}_gen_b));");
                    add($"mcpwm_dead_time_config_t {id}_dead = {{ .posedge_delay_ticks = {N("DeadTimeTicks",1)} }};");
                    add($"ESP_ERROR_CHECK(mcpwm_generator_set_dead_time({id}_gen, {id}_gen, &{id}_dead));");
                    add($"{id}_dead.posedge_delay_ticks = 0; {id}_dead.negedge_delay_ticks = {N("DeadTimeTicks",1)}; {id}_dead.flags.invert_output = true;");
                    add($"ESP_ERROR_CHECK(mcpwm_generator_set_dead_time({id}_gen, {id}_gen_b, &{id}_dead));");
                }
                add($"ESP_ERROR_CHECK(mcpwm_timer_enable({handle}));");
                add($"ESP_ERROR_CHECK(mcpwm_timer_start_stop({handle}, MCPWM_TIMER_START_NO_STOP));");
                break;
            case "SDM":
                add($"sdm_config_t {id}_cfg = {{ .gpio_num = {Pin("OUT")}, .clk_src = {Clock("SDM_CLK_SRC_DEFAULT")}, .sample_rate_hz = {N("SampleRateHz",1000000)} }};");
                add($"ESP_ERROR_CHECK(sdm_new_channel(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(sdm_channel_enable({handle}));");
                add($"ESP_ERROR_CHECK(sdm_channel_set_pulse_density({handle}, {N("Duty",0)}));");
                break;
            case "I2S":
                int direction=N("Direction",0);
                if(direction==2)declarations.AppendLine($"i2s_chan_handle_t {handle}_rx;");
                add($"i2s_chan_config_t {id}_chan = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_{index}, I2S_ROLE_MASTER);");
                add($"{id}_chan.dma_desc_num = {N("DmaDescriptors",6)}; {id}_chan.dma_frame_num = {N("DmaFrames",240)};");
                add($"ESP_ERROR_CHECK(i2s_new_channel(&{id}_chan, {(direction==1?"NULL":"&"+handle)}, {(direction==0?"NULL":"&"+handle+(direction==2?"_rx":""))}));");
                add($"i2s_std_config_t {id}_cfg = {{ .clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG({N("SampleRate",44100)}), .slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_{N("Bits",16)}BIT, I2S_SLOT_MODE_STEREO), .gpio_cfg = {{ .mclk = {Pin("MCLK")}, .bclk = {Pin("BCLK")}, .ws = {Pin("WS")}, .dout = {(direction==1?-1:Pin("DOUT"))}, .din = {(direction==0?-1:Pin("DIN"))} }} }};");
                if(p.ClockSource.Length>0)add($"{id}_cfg.clk_cfg.clk_src = {Clock("I2S_CLK_SRC_DEFAULT")};");
                add($"ESP_ERROR_CHECK(i2s_channel_init_std_mode({handle}, &{id}_cfg));");
                add($"ESP_ERROR_CHECK(i2s_channel_enable({handle}));");
                if(direction==2){add($"ESP_ERROR_CHECK(i2s_channel_init_std_mode({handle}_rx, &{id}_cfg));");add($"ESP_ERROR_CHECK(i2s_channel_enable({handle}_rx));");}
                break;
            case "EspTimer":
                declarations.AppendLine($"__attribute__((weak)) void mx_{id}_callback(void *arg) {{ (void)arg; }}");
                add($"esp_timer_create_args_t {id}_cfg = {{ .callback = mx_{id}_callback, .name = \"{id}\" }};");
                add($"ESP_ERROR_CHECK(esp_timer_create(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(esp_timer_start_periodic({handle}, {N("PeriodUs",1000000)}));");
                break;
            case "TWAI":
                includes.Add("esp_twai.h");
                add($"twai_onchip_node_config_t {id}_cfg = {{ .io_cfg = {{ .tx = {Pin("TX")}, .rx = {Pin("RX")}, .quanta_clk_out = -1, .bus_off_indicator = -1 }}, .bit_timing = {{ .bitrate = {N("BitRate",500)*1000} }}, .data_timing = {{ .bitrate = {N("DataRate",0)*1000} }}, .fail_retry_cnt = -1, .tx_queue_depth = 8, .flags.enable_listen_only = {N("ListenOnly",0)} }};");
                add($"ESP_ERROR_CHECK(twai_new_node_onchip(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(twai_node_enable({handle}));");
                break;
            case "USBSerialJTAG":
                add($"usb_serial_jtag_driver_config_t {id}_cfg = {{ .tx_buffer_size = {N("TxBuffer",256)}, .rx_buffer_size = {N("RxBuffer",256)} }};");
                add($"ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&{id}_cfg));");
                break;
            case "USB":
                includes.Add("esp_intr_alloc.h");
                declarations.AppendLine($"static void mx_{id}_events(void *arg) {{ (void)arg; for (;;) {{ uint32_t events; ESP_ERROR_CHECK(usb_host_lib_handle_events(portMAX_DELAY, &events)); }} }}");
                add($"usb_host_config_t {id}_cfg = {{ .skip_phy_setup = false, .intr_flags = ESP_INTR_FLAG_LEVEL1 }};");
                add($"ESP_ERROR_CHECK(usb_host_install(&{id}_cfg));");
                add($"ESP_ERROR_CHECK(xTaskCreate(mx_{id}_events, \"{id}\", {N("StackSize",4096)}, NULL, {N("Priority",5)}, NULL) == pdPASS ? ESP_OK : ESP_FAIL);");
                break;
            case "SDMMC":
                includes.Add("driver/sdmmc_host.h");
                declarations.AppendLine($"static sdmmc_host_t {id}_host;");
                declarations.AppendLine($"esp_err_t mx_{id}_init_card(sdmmc_card_t *card) {{ return sdmmc_card_init(&{id}_host, card); }}");
                add($"{id}_host = (sdmmc_host_t)SDMMC_HOST_DEFAULT();");
                add($"{id}_host.max_freq_khz = {N("ClockKHz",20000)};");
                add($"sdmmc_slot_config_t {id}_slot = SDMMC_SLOT_CONFIG_DEFAULT();");
                add($"{id}_slot.width = {N("Width",1)};");
                if(project.Target!="esp32")
                {
                    add($"{id}_slot.clk = {Pin("CLK")}; {id}_slot.cmd = {Pin("CMD")};");
                    for(int bit=0;bit<4;bit++)add($"{id}_slot.d{bit} = {Pin("D"+bit)};");
                }
                add($"{id}_slot.gpio_cd = {Pin("CD")}; {id}_slot.gpio_wp = {Pin("WP")};");
                add($"ESP_ERROR_CHECK(sdmmc_host_init()); ESP_ERROR_CHECK(sdmmc_host_init_slot({id}_host.slot, &{id}_slot));");
                break;
            case "Touch":
                int version=HardwareDatabase.Get(project.Target).Count("TOUCH_SENSOR_VERSION");
                string sample=version switch {1=>"TOUCH_SENSOR_V1_DEFAULT_SAMPLE_CONFIG(5.0, TOUCH_VOLT_LIM_L_0V5, TOUCH_VOLT_LIM_H_1V7)",2=>"TOUCH_SENSOR_V2_DEFAULT_SAMPLE_CONFIG(500, TOUCH_VOLT_LIM_L_0V5, TOUCH_VOLT_LIM_H_2V2)",_=>"TOUCH_SENSOR_V3_DEFAULT_SAMPLE_CONFIG2(3, 29, 8, 3)"};
                string threshold=version==1?"abs_active_thresh":"active_thresh";
                string extra=version switch {1=>", .charge_speed = TOUCH_CHARGE_SPEED_7, .init_charge_volt = TOUCH_INIT_CHARGE_VOLT_DEFAULT, .group = TOUCH_CHAN_TRIG_GROUP_BOTH",2=>", .charge_speed = TOUCH_CHARGE_SPEED_7, .init_charge_volt = TOUCH_INIT_CHARGE_VOLT_DEFAULT",_=>""};
                add($"static touch_sensor_sample_config_t {id}_sample[1] = {{ {sample} }};");
                add($"touch_sensor_config_t {id}_cfg = TOUCH_SENSOR_DEFAULT_BASIC_CONFIG(1, {id}_sample);");
                add($"ESP_ERROR_CHECK(touch_sensor_new_controller(&{id}_cfg, &{handle}));");
                add($"touch_channel_config_t {id}_chcfg = {{ .{threshold} = {{ {N("Threshold",1000)} }}{extra} }};");
                foreach(var assignment in project.Pins.Where(a=>a.Function.StartsWith(p.Instance+"_CH")))
                {
                    int ch=int.Parse(assignment.Function.Split("CH")[1]);
                    declarations.AppendLine($"touch_channel_handle_t {handle}_ch{ch};");
                    add($"ESP_ERROR_CHECK(touch_sensor_new_channel({handle}, {ch}, &{id}_chcfg, &{handle}_ch{ch}));");
                }
                add($"touch_sensor_filter_config_t {id}_filter = TOUCH_SENSOR_DEFAULT_FILTER_CONFIG();");
                add($"ESP_ERROR_CHECK(touch_sensor_config_filter({handle}, &{id}_filter));");
                add($"ESP_ERROR_CHECK(touch_sensor_enable({handle})); ESP_ERROR_CHECK(touch_sensor_start_continuous_scanning({handle}));");
                break;
            case "PARLIO":
                add($"parlio_tx_unit_config_t {id}_cfg = {{ .clk_src = {Clock("PARLIO_CLK_SRC_DEFAULT")}, .clk_in_gpio_num = -1, .output_clk_freq_hz = {N("ClockHz",1000000)}, .data_width = {N("Width",1)}, .clk_out_gpio_num = {Pin("CLK")}, .valid_gpio_num = {Pin("VALID")}, .trans_queue_depth = {N("QueueSize",4)}, .max_transfer_size = {N("TransferSize",4096)}, .sample_edge = PARLIO_SAMPLE_EDGE_POS, .bit_pack_order = PARLIO_BIT_PACK_ORDER_LSB }};");
                add($"for (int i = 0; i < PARLIO_TX_UNIT_MAX_DATA_WIDTH; ++i) {id}_cfg.data_gpio_nums[i] = -1;");
                for(int bit=0;bit<N("Width",1);bit++)add($"{id}_cfg.data_gpio_nums[{bit}] = {Pin("D"+bit)};");
                add($"ESP_ERROR_CHECK(parlio_new_tx_unit(&{id}_cfg, &{handle})); ESP_ERROR_CHECK(parlio_tx_unit_enable({handle}));");
                break;
            case "ETM":
                includes.Add("driver/gpio_etm.h");
                declarations.AppendLine($"static esp_etm_event_handle_t {id}_evt; static esp_etm_task_handle_t {id}_task;");
                add($"ESP_ERROR_CHECK(gpio_set_direction({Pin("IN")}, GPIO_MODE_INPUT)); ESP_ERROR_CHECK(gpio_set_direction({Pin("OUT")}, GPIO_MODE_OUTPUT));");
                add($"gpio_etm_event_config_t {id}_ecfg = {{ .edge = (gpio_etm_event_edge_t){N("Edge",1)} }};");
                add($"gpio_etm_task_config_t {id}_tcfg = {{ .action = (gpio_etm_task_action_t){N("Action",3)} }};");
                add($"esp_etm_channel_config_t {id}_cfg = {{0}};");
                add($"ESP_ERROR_CHECK(gpio_new_etm_event(&{id}_ecfg, &{id}_evt)); ESP_ERROR_CHECK(gpio_etm_event_bind_gpio({id}_evt, {Pin("IN")}));");
                add($"ESP_ERROR_CHECK(gpio_new_etm_task(&{id}_tcfg, &{id}_task)); ESP_ERROR_CHECK(gpio_etm_task_add_gpio({id}_task, {Pin("OUT")}));");
                add($"ESP_ERROR_CHECK(esp_etm_new_channel(&{id}_cfg, &{handle})); ESP_ERROR_CHECK(esp_etm_channel_connect({handle}, {id}_evt, {id}_task)); ESP_ERROR_CHECK(esp_etm_channel_enable({handle}));");
                break;
            case "PPA":
                string operation=N("Operation",0) switch{1=>"PPA_OPERATION_BLEND",2=>"PPA_OPERATION_FILL",_=>"PPA_OPERATION_SRM"};
                add($"ppa_client_config_t {id}_cfg = {{ .oper_type = {operation}, .max_pending_trans_num = {N("QueueSize",1)} }};");
                add($"ESP_ERROR_CHECK(ppa_register_client(&{id}_cfg, &{handle}));");
                break;
            case "JpegDecode":
            case "JpegEncode":
                string engine=p.Kind=="JpegDecode"?"decode":"encode";
                add($"jpeg_{engine}_engine_cfg_t {id}_cfg = {{ .intr_priority = {N("InterruptPriority",0)}, .timeout_ms = {N("TimeoutMs",100)} }};");
                add($"ESP_ERROR_CHECK(jpeg_new_{engine}r_engine(&{id}_cfg, &{handle}));");
                break;
            case "LCD":
                includes.Add("esp_lcd_panel_ops.h");
                string color=profile.IsSixOrNewer?".in_color_format = LCD_COLOR_FMT_RGB565, .out_color_format = LCD_COLOR_FMT_RGB565":".bits_per_pixel = 16";
                add($"esp_lcd_rgb_panel_config_t {id}_cfg = {{ .clk_src = {Clock("LCD_CLK_SRC_DEFAULT")}, .data_width = 16, {color}, .num_fbs = 1, .pclk_gpio_num = {Pin("PCLK")}, .hsync_gpio_num = {Pin("HSYNC")}, .vsync_gpio_num = {Pin("VSYNC")}, .de_gpio_num = {Pin("DE")}, .disp_gpio_num = {Pin("DISP")}, .flags.fb_in_psram = {N("Psram",0)},");
                add($"    .timings = {{ .pclk_hz = {N("PixelClock",8000000)}, .h_res = {N("Width",320)}, .v_res = {N("Height",240)}, .hsync_pulse_width = {N("Hsync",10)}, .hsync_back_porch = {N("Hbp",20)}, .hsync_front_porch = {N("Hfp",10)}, .vsync_pulse_width = {N("Vsync",2)}, .vsync_back_porch = {N("Vbp",8)}, .vsync_front_porch = {N("Vfp",4)}, .flags.pclk_active_neg = {N("PclkNeg",0)} }},");
                add($"    .data_gpio_nums = {{ {string.Join(", ",Enumerable.Range(0,16).Select(n=>Pin("D"+n)))} }} }};");
                add($"ESP_ERROR_CHECK(esp_lcd_new_rgb_panel(&{id}_cfg, &{handle})); ESP_ERROR_CHECK(esp_lcd_panel_reset({handle})); ESP_ERROR_CHECK(esp_lcd_panel_init({handle}));");
                break;
            case "IEEE802154":
                add("ESP_ERROR_CHECK(esp_ieee802154_enable());");
                add($"ESP_ERROR_CHECK(esp_ieee802154_set_channel({N("Channel",15)})); ESP_ERROR_CHECK(esp_ieee802154_set_panid({N("PanId",4660)})); ESP_ERROR_CHECK(esp_ieee802154_set_short_address({N("ShortAddress",1)}));");
                break;
            case "AnalogComparator":
                bool external=N("ExternalReference",0)==1;
                add($"ana_cmpr_config_t {id}_cfg = {{ .unit = (ana_cmpr_unit_t){index}, .clk_src = {Clock("ANA_CMPR_CLK_SRC_DEFAULT")}, .ref_src = ANA_CMPR_REF_SRC_{(external?"EXTERNAL":"INTERNAL")}, .cross_type = (ana_cmpr_cross_type_t){N("CrossType",3)}, .intr_priority = {N("InterruptPriority",0)} }};");
                add($"ESP_ERROR_CHECK(ana_cmpr_new_unit(&{id}_cfg, &{handle}));");
                if(!external){add($"ana_cmpr_internal_ref_config_t {id}_ref = {{ .ref_volt = (ana_cmpr_ref_voltage_t){N("ReferencePercent",5)} }};");add($"ESP_ERROR_CHECK(ana_cmpr_set_internal_reference({handle}, &{id}_ref));");}
                if(N("DebounceUs",0)>0){add($"ana_cmpr_debounce_config_t {id}_db = {{ .wait_us = {N("DebounceUs",0)} }};");add($"ESP_ERROR_CHECK(ana_cmpr_set_debounce({handle}, &{id}_db));");}
                if(N("CrossType",3)!=0)
                {
                    declarations.AppendLine($"__attribute__((weak)) bool mx_{id}_cross(ana_cmpr_handle_t h, const ana_cmpr_cross_event_data_t *e, void *ctx) {{ (void)h; (void)e; (void)ctx; return false; }}");
                    add($"ana_cmpr_event_callbacks_t {id}_callbacks = {{ .on_cross = mx_{id}_cross }};");add($"ESP_ERROR_CHECK(ana_cmpr_register_event_callbacks({handle}, &{id}_callbacks, NULL));");
                }
                add($"ESP_ERROR_CHECK(ana_cmpr_enable({handle}));");
                break;
            case "SDIO":
                includes.Add("esp_attr.h");
                declarations.AppendLine($"DMA_ATTR static uint8_t {id}_buffers[{N("BufferCount",4)}][{N("BufferSize",256)}];");
                add($"sdio_slave_config_t {id}_cfg = {{ .timing = SDIO_SLAVE_TIMING_{(N("HighSpeed",1)==1?"PSEND_PSAMPLE":"NSEND_PSAMPLE")}, .sending_mode = SDIO_SLAVE_SEND_{(N("PacketMode",1)==1?"PACKET":"STREAM")}, .send_queue_size = {N("SendQueue",8)}, .recv_buffer_size = {N("BufferSize",256)}, .flags = {(N("HighSpeed",1)==1?"SDIO_SLAVE_FLAG_HIGH_SPEED":"SDIO_SLAVE_FLAG_DEFAULT_SPEED")} }};");
                add($"ESP_ERROR_CHECK(sdio_slave_initialize(&{id}_cfg));");
                add($"for (int i = 0; i < {N("BufferCount",4)}; ++i) {{ sdio_slave_buf_handle_t b = sdio_slave_recv_register_buf({id}_buffers[i]); ESP_ERROR_CHECK(b ? ESP_OK : ESP_ERR_NO_MEM); ESP_ERROR_CHECK(sdio_slave_recv_load_buf(b)); }}");
                add("ESP_ERROR_CHECK(sdio_slave_start());");
                break;
            case "Ethernet":
                includes.UnionWith(["esp_eth_mac_esp.h","esp_eth_phy.h","esp_eth_netif_glue.h","esp_netif.h"]);
                string phy=N("Phy",0) switch{1=>"lan87xx",2=>"ip101",3=>"rtl8201",4=>"dp83848",_=>"generic"};
                add($"eth_mac_config_t {id}_mac_cfg = ETH_MAC_DEFAULT_CONFIG(); eth_phy_config_t {id}_phy_cfg = ETH_PHY_DEFAULT_CONFIG();");
                add($"{id}_phy_cfg.phy_addr = {N("PhyAddress",-1)}; {id}_phy_cfg.reset_gpio_num = {Pin("RESET")};");
                add($"eth_esp32_emac_config_t {id}_io = ETH_ESP32_EMAC_DEFAULT_CONFIG();");
                add($"{id}_io.smi_gpio.mdc_num = {Pin("MDC")}; {id}_io.smi_gpio.mdio_num = {Pin("MDIO")}; {id}_io.intr_priority = {N("InterruptPriority",0)};");
                add($"{id}_io.clock_config.rmii.clock_mode = EMAC_CLK_EXT_IN; {id}_io.clock_config.rmii.clock_gpio = {Pin("REFCLK")};");
                if(project.Target=="esp32p4")
                {
                    foreach(var (field,signal) in new[]{("tx_en_num","TXEN"),("txd0_num","TXD0"),("txd1_num","TXD1"),("crs_dv_num","CRSDV"),("rxd0_num","RXD0"),("rxd1_num","RXD1")})
                        add($"{id}_io.emac_dataif_gpio.rmii.{field} = {Pin(signal)};");
                }
                add($"esp_eth_mac_t *{id}_mac = esp_eth_mac_new_esp32(&{id}_io, &{id}_mac_cfg); ESP_ERROR_CHECK({id}_mac ? ESP_OK : ESP_ERR_NO_MEM);");
                add($"esp_eth_phy_t *{id}_phy = esp_eth_phy_new_{phy}(&{id}_phy_cfg); ESP_ERROR_CHECK({id}_phy ? ESP_OK : ESP_ERR_NO_MEM);");
                add($"esp_eth_config_t {id}_cfg = ETH_DEFAULT_CONFIG({id}_mac, {id}_phy); ESP_ERROR_CHECK(esp_eth_driver_install(&{id}_cfg, &{handle}));");
                add($"esp_netif_config_t {id}_net = ESP_NETIF_DEFAULT_ETH(); esp_netif_t *{id}_netif = esp_netif_new(&{id}_net); ESP_ERROR_CHECK({id}_netif ? ESP_OK : ESP_ERR_NO_MEM);");
                add($"ESP_ERROR_CHECK(esp_netif_attach({id}_netif, esp_eth_new_netif_glue({handle}))); ");
                if(N("Start",1)==1)add($"ESP_ERROR_CHECK(esp_eth_start({handle}));");
                break;
            case "Camera":
                add($"esp_cam_ctlr_dvp_pin_config_t {id}_pins = {{ .data_width = CAM_CTLR_DATA_WIDTH_8, .data_io = {{ {string.Join(", ",Enumerable.Range(0,8).Select(n=>Pin("D"+n)))} }}, .vsync_io = {Pin("VSYNC")}, .de_io = {Pin("DE")}, .pclk_io = {Pin("PCLK")}, .xclk_io = {Pin("XCLK")} }};");
                add($"esp_cam_ctlr_dvp_config_t {id}_cfg = {{ .ctlr_id = {index}, .clk_src = {Clock("CAM_CLK_SRC_DEFAULT")}, .h_res = {N("Width",320)}, .v_res = {N("Height",240)}, .input_data_color_type = {(N("Format",0)==1?"CAM_CTLR_COLOR_YUV422":"CAM_CTLR_COLOR_RGB565")}, .pic_format_jpeg = {(N("Format",0)==2?1:0)}, .byte_swap_en = {N("ByteSwap",0)}, .pin = &{id}_pins, .external_xtal = {(Pin("XCLK")<0?1:0)}, .xclk_freq = {N("XclkHz",20000000)}, .dma_burst_size = 64 }};");
                add($"ESP_ERROR_CHECK(esp_cam_new_dvp_ctlr(&{id}_cfg, &{handle}));");
                break;
            case "MIPI_CSI":
                add($"esp_cam_ctlr_csi_config_t {id}_cfg = {{ .ctlr_id = {index}, .clk_src = MIPI_CSI_PHY_CLK_SRC_DEFAULT, .h_res = {N("Width",640)}, .v_res = {N("Height",480)}, .lane_bit_rate_mbps = {N("LaneMbps",500)}, .data_lane_num = {N("Lanes",2)}, .input_data_color_type = CAM_CTLR_COLOR_RAW{N("InputBits",8)}, .output_data_color_type = CAM_CTLR_COLOR_RGB565, .queue_items = {N("QueueSize",1)} }};");
                add($"ESP_ERROR_CHECK(esp_cam_new_csi_ctlr(&{id}_cfg, &{handle}));");
                break;
            case "MIPI_DSI":
                declarations.AppendLine($"esp_lcd_panel_io_handle_t {handle}_dbi;");
                add($"esp_lcd_dsi_bus_config_t {id}_cfg = {{ .bus_id = {index}, .num_data_lanes = {N("Lanes",2)}, .lane_bit_rate_mbps = {N("LaneMbps",500)} }};");
                add($"ESP_ERROR_CHECK(esp_lcd_new_dsi_bus(&{id}_cfg, &{handle}));");
                add($"esp_lcd_dbi_io_config_t {id}_dbi_cfg = {{ .virtual_channel = 0, .lcd_cmd_bits = 8, .lcd_param_bits = 8 }};");
                add($"ESP_ERROR_CHECK(esp_lcd_new_panel_io_dbi({handle}, &{id}_dbi_cfg, &{handle}_dbi));");
                if(N("Dpi",0)==1)
                {
                    declarations.AppendLine($"esp_lcd_panel_handle_t {handle}_dpi;");
                    string pixel=profile.IsSixOrNewer?".in_color_format = LCD_COLOR_FMT_RGB565, .out_color_format = LCD_COLOR_FMT_RGB565":".pixel_format = LCD_COLOR_PIXEL_FORMAT_RGB565";
                    add($"esp_lcd_dpi_panel_config_t {id}_dpi_cfg = {{ .virtual_channel = 0, .dpi_clk_src = MIPI_DSI_DPI_CLK_SRC_DEFAULT, .dpi_clock_freq_mhz = {N("PixelClockMHz",30)}, {pixel}, .num_fbs = 1, .video_timing = {{ .h_size = {N("Width",800)}, .v_size = {N("Height",480)}, .hsync_pulse_width = {N("Hsync",10)}, .hsync_back_porch = {N("Hbp",20)}, .hsync_front_porch = {N("Hfp",20)}, .vsync_pulse_width = {N("Vsync",2)}, .vsync_back_porch = {N("Vbp",8)}, .vsync_front_porch = {N("Vfp",8)} }} }};");
                    add($"ESP_ERROR_CHECK(esp_lcd_new_panel_dpi({handle}, &{id}_dpi_cfg, &{handle}_dpi));");
                }
                break;
            case "ISP":
                add($"esp_isp_processor_cfg_t {id}_cfg = {{ .clk_src = {Clock("ISP_CLK_SRC_DEFAULT")}, .clk_hz = {N("ClockHz",80000000)}, .input_data_source = ISP_INPUT_DATA_SOURCE_CSI, .input_data_color_type = ISP_COLOR_RAW{N("InputBits",8)}, .output_data_color_type = ISP_COLOR_RGB565, .h_res = {N("Width",640)}, .v_res = {N("Height",480)}, .intr_priority = {N("InterruptPriority",0)} }};");
                add($"ESP_ERROR_CHECK(esp_isp_new_processor(&{id}_cfg, &{handle})); ESP_ERROR_CHECK(esp_isp_enable({handle}));");
                break;
            case "Thread":
                includes.UnionWith(["esp_vfs_eventfd.h","esp_openthread_types.h","esp_openthread_netif_glue.h","esp_netif.h","esp_openthread_lock.h"]);
                declarations.AppendLine($"static esp_openthread_platform_config_t {id}_platform = {{ .radio_config = {{ .radio_mode = RADIO_MODE_NATIVE }}, .host_config = {{ .host_connection_mode = HOST_CONNECTION_MODE_NONE }}, .port_config = {{ .storage_partition_name = \"nvs\", .netif_queue_size = 10, .task_queue_size = 10 }} }};");
                declarations.AppendLine($"static void mx_{id}_task(void *arg) {{ (void)arg; ESP_ERROR_CHECK(esp_openthread_init(&{id}_platform)); esp_netif_config_t net_cfg = ESP_NETIF_DEFAULT_OPENTHREAD(); esp_netif_t *netif = esp_netif_new(&net_cfg); ESP_ERROR_CHECK(netif ? ESP_OK : ESP_ERR_NO_MEM); ESP_ERROR_CHECK(esp_netif_attach(netif, esp_openthread_netif_glue_init(&{id}_platform))); {(N("AutoStart",0)==1?"ESP_ERROR_CHECK(esp_openthread_auto_start(NULL)); ":"")}ESP_ERROR_CHECK(esp_openthread_launch_mainloop()); vTaskDelete(NULL); }}");
                add($"esp_vfs_eventfd_config_t {id}_eventfd = {{ .max_fds = 3 }}; ESP_ERROR_CHECK(esp_vfs_eventfd_register(&{id}_eventfd));");
                add($"ESP_ERROR_CHECK(xTaskCreate(mx_{id}_task, \"thread\", 8192, NULL, 5, NULL) == pdPASS ? ESP_OK : ESP_ERR_NO_MEM);");
                break;
            case "Zigbee":
                includes.Add("ha/esp_zigbee_ha_standard.h");
                int role=N("Role",0);
                string roleName=role switch{1=>"ESP_ZB_DEVICE_TYPE_ROUTER",2=>"ESP_ZB_DEVICE_TYPE_COORDINATOR",_=>"ESP_ZB_DEVICE_TYPE_ED"};
                string nwk=role==0?".nwk_cfg.zed_cfg = { .ed_timeout = ESP_ZB_ED_AGING_TIMEOUT_64MIN, .keep_alive = 3000 }":".nwk_cfg.zczr_cfg = { .max_children = 10 }";
                string commissioning=N("Commissioning",0)==1?$"if ((type == ESP_ZB_BDB_SIGNAL_DEVICE_FIRST_START || type == ESP_ZB_BDB_SIGNAL_DEVICE_REBOOT) && signal->esp_err_status == ESP_OK && esp_zb_bdb_is_factory_new()) (void)esp_zb_bdb_start_top_level_commissioning({(role==2?"ESP_ZB_BDB_MODE_NETWORK_FORMATION":"ESP_ZB_BDB_MODE_NETWORK_STEERING")});":"";
                if(role==2&&N("Commissioning",0)==1)commissioning+=" if (type == ESP_ZB_BDB_SIGNAL_FORMATION && signal->esp_err_status == ESP_OK) (void)esp_zb_bdb_start_top_level_commissioning(ESP_ZB_BDB_MODE_NETWORK_STEERING);";
                declarations.AppendLine($"__attribute__((weak)) void esp_zb_app_signal_handler(esp_zb_app_signal_t *signal) {{ esp_zb_app_signal_type_t type = (esp_zb_app_signal_type_t)*signal->p_app_signal; if (type == ESP_ZB_ZDO_SIGNAL_SKIP_STARTUP) (void)esp_zb_bdb_start_top_level_commissioning(ESP_ZB_BDB_MODE_INITIALIZATION); {commissioning} }}");
                declarations.AppendLine($"static void mx_{id}_task(void *arg) {{ (void)arg; esp_zb_cfg_t network = {{ .esp_zb_role = {roleName}, .install_code_policy = false, {nwk} }}; esp_zb_init(&network); esp_zb_on_off_light_cfg_t light = ESP_ZB_DEFAULT_ON_OFF_LIGHT_CONFIG(); esp_zb_ep_list_t *ep = esp_zb_on_off_light_ep_create({N("Endpoint",10)}, &light); ESP_ERROR_CHECK(ep ? ESP_OK : ESP_ERR_NO_MEM); esp_zb_device_register(ep); esp_zb_set_primary_network_channel_set(1UL << {N("Channel",15)}); ESP_ERROR_CHECK(esp_zb_start(false)); esp_zb_stack_main_loop(); vTaskDelete(NULL); }}");
                add($"esp_zb_platform_config_t {id}_cfg = {{ .radio_config = {{ .radio_mode = ZB_RADIO_MODE_NATIVE }}, .host_config = {{ .host_connection_mode = ZB_HOST_CONNECTION_MODE_NONE }} }};");
                add($"ESP_ERROR_CHECK(esp_zb_platform_config(&{id}_cfg)); ESP_ERROR_CHECK(xTaskCreate(mx_{id}_task, \"zigbee\", 8192, NULL, 5, NULL) == pdPASS ? ESP_OK : ESP_ERR_NO_MEM);");
                break;
            case "H264":
                declarations.AppendLine($"esp_h264_enc_t *{handle};");
                add($"esp_h264_enc_cfg_hw_t {id}_cfg = {{ .gop = {N("Gop",30)}, .fps = {N("Fps",30)}, .res = {{ .width = {N("Width",640)}, .height = {N("Height",480)} }}, .rc = {{ .bitrate = {N("Bitrate",1000000)}, .qp_min = {N("QpMin",26)}, .qp_max = {N("QpMax",30)} }}, .pic_type = ESP_H264_RAW_FMT_O_UYY_E_VYY }};");
                add($"ESP_ERROR_CHECK(esp_h264_enc_hw_new(&{id}_cfg, &{handle}) == ESP_H264_ERR_OK ? ESP_OK : ESP_FAIL);");
                add($"ESP_ERROR_CHECK(esp_h264_enc_open({handle}) == ESP_H264_ERR_OK ? ESP_OK : ESP_FAIL);");
                break;
            case "USBDevice":
                includes.UnionWith(["tinyusb_default_config.h","tinyusb_cdc_acm.h"]);
                add($"const tinyusb_config_t {id}_cfg = TINYUSB_DEFAULT_CONFIG(); ESP_ERROR_CHECK(tinyusb_driver_install(&{id}_cfg));");
                add($"tinyusb_config_cdcacm_t {id}_cdc = {{ .cdc_port = TINYUSB_CDC_ACM_0 }}; ESP_ERROR_CHECK(tinyusb_cdcacm_init(&{id}_cdc));");
                break;
            case "LP_UART":
                add($"lp_core_uart_cfg_t {id}_cfg = LP_CORE_UART_DEFAULT_CONFIG();");
                add($"{id}_cfg.uart_pin_cfg.tx_io_num = {Pin("TX")}; {id}_cfg.uart_pin_cfg.rx_io_num = {Pin("RX")}; {id}_cfg.uart_pin_cfg.rts_io_num = -1; {id}_cfg.uart_pin_cfg.cts_io_num = -1;");
                add($"{id}_cfg.uart_proto_cfg.baud_rate = {N("BaudRate",115200)}; {id}_cfg.uart_proto_cfg.data_bits = UART_DATA_{N("DataBits",8)}_BITS; {id}_cfg.uart_proto_cfg.parity = {(N("Parity",0) switch{1=>"UART_PARITY_EVEN",2=>"UART_PARITY_ODD",_=>"UART_PARITY_DISABLE"})}; {id}_cfg.uart_proto_cfg.stop_bits = UART_STOP_BITS_{N("StopBits",1)};");
                add($"ESP_ERROR_CHECK(lp_core_uart_init(&{id}_cfg));");
                break;
            case "LP_I2C":
                add($"lp_core_i2c_cfg_t {id}_cfg = LP_CORE_I2C_DEFAULT_CONFIG();");
                add($"{id}_cfg.i2c_pin_cfg.sda_io_num = {Pin("SDA")}; {id}_cfg.i2c_pin_cfg.scl_io_num = {Pin("SCL")}; {id}_cfg.i2c_timing_cfg.clk_speed_hz = {N("SpeedHz",100000)};");
                add($"ESP_ERROR_CHECK(lp_core_i2c_master_init(LP_I2C_NUM_0, &{id}_cfg));");
                break;
        }
    }
}
