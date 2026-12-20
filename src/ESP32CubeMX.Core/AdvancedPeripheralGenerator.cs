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
        ["IEEE802154"]=new("esp_ieee802154.h","","ieee802154")
    };

    public static string? Component(string kind, IdfVersionProfile profile) => Bindings.TryGetValue(kind,out var binding)
        ? (profile.UsesGranularDriverComponents || binding.Component is "esp_timer" or "usb" or "esp_hw_support" or "ieee802154" ? binding.Component : "driver") : null;

    public static void Header(PeripheralConfig p, ISet<string> includes, List<string> declarations)
    {
        if(!Bindings.TryGetValue(p.Kind,out var binding))return;
        includes.Add(binding.Header);
        if(binding.Handle.Length>0)declarations.Add($"extern {binding.Handle} mx_{p.Instance.ToLowerInvariant()};");
        if(p.Kind=="SDMMC")declarations.Add($"esp_err_t mx_{p.Instance.ToLowerInvariant()}_init_card(sdmmc_card_t *card);");
    }

    public static void Render(ProjectConfig project, PeripheralConfig p, int index, IdfVersionProfile profile,ISet<string> includes, StringBuilder declarations, Action<string> add)
    {
        if(!Bindings.TryGetValue(p.Kind,out var binding))throw new InvalidOperationException($"{p.Instance} 无代码生成适配。");
        string id=p.Instance.ToLowerInvariant(), handle="mx_"+id;
        int N(string key,int fallback)=>ConfigValidator.Number(p,key,fallback);
        int Pin(string signal)=>project.Pins.FirstOrDefault(a=>a.Function==p.Instance+"_"+signal)?.Pin??-1;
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
                add($"ESP_ERROR_CHECK(temperature_sensor_install(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(temperature_sensor_enable({handle}));");
                break;
            case "PCNT":
                add($"pcnt_unit_config_t {id}_cfg = {{ .low_limit = {N("LowLimit",-1000)}, .high_limit = {N("HighLimit",1000)} }};");
                add($"ESP_ERROR_CHECK(pcnt_new_unit(&{id}_cfg, &{handle}));");
                declarations.AppendLine($"static pcnt_channel_handle_t {id}_channel;");
                add($"pcnt_chan_config_t {id}_io = {{ .edge_gpio_num = {Pin("EDGE")}, .level_gpio_num = {Pin("LEVEL")} }};");
                add($"ESP_ERROR_CHECK(pcnt_new_channel({handle}, &{id}_io, &{id}_channel));");
                add($"ESP_ERROR_CHECK(pcnt_channel_set_edge_action({id}_channel, PCNT_CHANNEL_EDGE_ACTION_INCREASE, PCNT_CHANNEL_EDGE_ACTION_HOLD));");
                add($"ESP_ERROR_CHECK(pcnt_channel_set_level_action({id}_channel, PCNT_CHANNEL_LEVEL_ACTION_KEEP, PCNT_CHANNEL_LEVEL_ACTION_KEEP));");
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
                int words=HardwareDatabase.Get(project.Target).Count("RMT_MEM_WORDS_PER_CHANNEL");
                if(words<=0)throw new InvalidOperationException("RMT 内存块长度资料缺失。");
                add($"rmt_{mode}_channel_config_t {id}_cfg = {{ .gpio_num = {Pin(tx?"OUT":"IN")}, .clk_src = RMT_CLK_SRC_DEFAULT, .resolution_hz = {N("ResolutionHz",1000000)}, .mem_block_symbols = {words}, {(tx?$".trans_queue_depth = {N("QueueSize",4)}, ":"")}.flags.invert_{(tx?"out":"in")} = {N("Invert",0)} }};");
                add($"ESP_ERROR_CHECK(rmt_new_{mode}_channel(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(rmt_enable({handle}));");
                break;
            case "MCPWM":
                int ticks=1000000/N("FrequencyHz",1000);
                add($"mcpwm_timer_config_t {id}_cfg = {{ .group_id = {index}, .clk_src = MCPWM_TIMER_CLK_SRC_DEFAULT, .resolution_hz = 1000000, .period_ticks = {ticks}, .count_mode = MCPWM_TIMER_COUNT_MODE_UP }};");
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
                add($"sdm_config_t {id}_cfg = {{ .gpio_num = {Pin("OUT")}, .clk_src = SDM_CLK_SRC_DEFAULT, .sample_rate_hz = {N("SampleRateHz",1000000)} }};");
                add($"ESP_ERROR_CHECK(sdm_new_channel(&{id}_cfg, &{handle}));");
                add($"ESP_ERROR_CHECK(sdm_channel_enable({handle}));");
                add($"ESP_ERROR_CHECK(sdm_channel_set_pulse_density({handle}, {N("Duty",0)}));");
                break;
            case "I2S":
                int direction=N("Direction",0);
                if(direction==2)declarations.AppendLine($"i2s_chan_handle_t {handle}_rx;");
                add($"i2s_chan_config_t {id}_chan = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_{index}, I2S_ROLE_MASTER);");
                add($"ESP_ERROR_CHECK(i2s_new_channel(&{id}_chan, {(direction==1?"NULL":"&"+handle)}, {(direction==0?"NULL":"&"+handle+(direction==2?"_rx":""))}));");
                add($"i2s_std_config_t {id}_cfg = {{ .clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG({N("SampleRate",44100)}), .slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_{N("Bits",16)}BIT, I2S_SLOT_MODE_STEREO), .gpio_cfg = {{ .mclk = {Pin("MCLK")}, .bclk = {Pin("BCLK")}, .ws = {Pin("WS")}, .dout = {Pin("DOUT")}, .din = {Pin("DIN")} }} }};");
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
                add($"parlio_tx_unit_config_t {id}_cfg = {{ .clk_src = PARLIO_CLK_SRC_DEFAULT, .clk_in_gpio_num = -1, .output_clk_freq_hz = {N("ClockHz",1000000)}, .data_width = {N("Width",1)}, .clk_out_gpio_num = {Pin("CLK")}, .valid_gpio_num = {Pin("VALID")}, .trans_queue_depth = {N("QueueSize",4)}, .max_transfer_size = {N("TransferSize",4096)}, .sample_edge = PARLIO_SAMPLE_EDGE_POS, .bit_pack_order = PARLIO_BIT_PACK_ORDER_LSB }};");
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
                add($"esp_lcd_rgb_panel_config_t {id}_cfg = {{ .clk_src = LCD_CLK_SRC_DEFAULT, .data_width = 16, {color}, .num_fbs = 1, .pclk_gpio_num = {Pin("PCLK")}, .hsync_gpio_num = {Pin("HSYNC")}, .vsync_gpio_num = {Pin("VSYNC")}, .de_gpio_num = {Pin("DE")}, .disp_gpio_num = {Pin("DISP")}, .flags.fb_in_psram = {N("Psram",0)},");
                add($"    .timings = {{ .pclk_hz = {N("PixelClock",8000000)}, .h_res = {N("Width",320)}, .v_res = {N("Height",240)}, .hsync_pulse_width = {N("Hsync",10)}, .hsync_back_porch = {N("Hbp",20)}, .hsync_front_porch = {N("Hfp",10)}, .vsync_pulse_width = {N("Vsync",2)}, .vsync_back_porch = {N("Vbp",8)}, .vsync_front_porch = {N("Vfp",4)}, .flags.pclk_active_neg = {N("PclkNeg",0)} }},");
                add($"    .data_gpio_nums = {{ {string.Join(", ",Enumerable.Range(0,16).Select(n=>Pin("D"+n)))} }} }};");
                add($"ESP_ERROR_CHECK(esp_lcd_new_rgb_panel(&{id}_cfg, &{handle})); ESP_ERROR_CHECK(esp_lcd_panel_reset({handle})); ESP_ERROR_CHECK(esp_lcd_panel_init({handle}));");
                break;
            case "IEEE802154":
                add("ESP_ERROR_CHECK(esp_ieee802154_enable());");
                add($"ESP_ERROR_CHECK(esp_ieee802154_set_channel({N("Channel",15)})); ESP_ERROR_CHECK(esp_ieee802154_set_panid({N("PanId",4660)})); ESP_ERROR_CHECK(esp_ieee802154_set_short_address({N("ShortAddress",1)}));");
                break;
        }
    }
}
