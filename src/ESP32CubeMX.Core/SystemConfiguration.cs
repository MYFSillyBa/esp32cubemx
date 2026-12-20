using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static class SystemConfiguration
{
    public static readonly string[] RtosKinds=["Queue","BinarySemaphore","CountingSemaphore","Mutex","RecursiveMutex","EventGroup","Timer"];

    public static bool HasUlpWake(ProjectConfig project)=>ConfigValidator.EffectivePeripherals(project).Any(p=>p.Kind=="ULP"&&ConfigValidator.Number(p,"WakeEvery",0)>0);

    public static bool Ext1Wake(ProjectConfig project,int gpio)
    {
        var soc=HardwareDatabase.Get(project.Target);
        return soc.Count("PM_SUPPORT_EXT1_WAKEUP")>0&&soc.RtcPins.Contains(gpio)&&!(project.Target=="esp32h2"&&gpio==7);
    }

    public static IEnumerable<int> WakePins(ProjectConfig project,string mode)=>ChipCatalog.Get(project.Target).Pins
        .Where(pin=>!pin.Reserved&&PackageCatalog.IsExposed(project,pin.Number)&&!ConfigValidator.IsMemoryReserved(project,pin.Number))
        .Where(pin=>mode=="Light"||mode=="Deep"&&(Ext1Wake(project,pin.Number)||HardwareDatabase.Get(project.Target).DeepWakePins.Contains(pin.Number)))
        .Where(pin=>project.Pins.All(p=>p.Pin!=pin.Number||p.Function is "GPIO_Input" or "GPIO_Interrupt" ||mode=="Deep"&&p.Function=="GPIO_RTC_Input"))
        .Select(pin=>pin.Number);

    public static void Validate(ProjectConfig project,Action<string> error)
    {
        var p=project.Power;
        var chip=ChipCatalog.Get(project.Target);
        if(p.DynamicFrequency && (!chip.CpuFrequenciesMHz.Contains(p.MinimumMHz)||p.MinimumMHz>project.CpuFrequencyMHz))error("最低 CPU 频率必须受当前芯片支持，且小于或等于最高频率。");
        if(p.AutomaticLightSleep&&!p.DynamicFrequency)error("自动 Light Sleep 需要启用动态频率调整。");
        if(p.SleepMode is not ("None" or "Light" or "Deep"))error("睡眠模式不正确。");
        if(p.WakeupMicroseconds<0 || (p.SleepMode!="None"&&p.WakeupMicroseconds==0&&p.WakeupGpio<0&&!(p.SleepMode=="Deep"&&HasUlpWake(project))))error("睡眠模式至少需要一个唤醒源。");
        if(p.WakeupGpio>=0)
        {
            if(!WakePins(project,p.SleepMode).Contains(p.WakeupGpio))error("当前休眠模式不支持指定唤醒 GPIO，或该引脚已分配给其他功能。");
        }
        if(p.MipiLdoChannel!=-1&&(project.Target!="esp32p4"||p.MipiLdoChannel is <1 or >4||p.MipiLdoVoltageMv is <1800 or >3300))error("MIPI DPHY 电源 LDO 参数无效。");
        if(project.Watchdog.Configure&&(project.Watchdog.InterruptTimeoutMs is <10 or >10000||project.Watchdog.TaskTimeoutSeconds is <1 or >60))error("看门狗超时时间无效。");
        if(!double.IsFinite(p.ActiveMa)||!double.IsFinite(p.SleepMa)||!double.IsFinite(p.DutyPercent)||!double.IsFinite(p.BatteryMah)||p.ActiveMa<0||p.SleepMa<0||p.DutyPercent is <0 or >100||p.BatteryMah<=0)error("功耗估算参数不正确。");
        if(project.EnableWifi)
        {
            var w=project.Wireless;
            if(w.WifiMode is not ("STA" or "AP" or "APSTA"))error("Wi-Fi 工作模式不正确。");
            if(Encoding.UTF8.GetByteCount(w.StaSsid)>32||Encoding.UTF8.GetByteCount(w.ApSsid)>32||w.StaPassword.Contains('\0')||w.ApPassword.Contains('\0'))error("Wi-Fi SSID 最多 32 字节，密码不得包含 NUL 字符。");
            if(w.StaPassword.Length>0&&Encoding.UTF8.GetByteCount(w.StaPassword) is <8 or >63)error("Wi-Fi STA 密码长度应为 8–63 字节。");
            if(w.WifiMode is "AP" or "APSTA")
            {
                if(w.ApSsid.Length==0||w.ApChannel is <1 or >13||w.ApConnections is <1 or >8)error("Wi-Fi AP 参数无效。");
                if(w.ApPassword.Length>0&&Encoding.UTF8.GetByteCount(w.ApPassword) is <8 or >63)error("Wi-Fi AP 密码长度应为 8–63 字节。");
            }
        }
        if(project.EnableBluetooth)
        {
            var w=project.Wireless;
            if(w.BluetoothMode is not ("BLE" or "Classic"))error("蓝牙工作模式无效。");
            if(w.BluetoothMode=="Classic"&&!HardwareDatabase.Get(project.Target).Supports("BT_CLASSIC"))error("该芯片不支持经典蓝牙。");
            if(Encoding.UTF8.GetByteCount(w.BluetoothName) is <1 or >20||w.BluetoothName.Contains('\0'))error("蓝牙设备名称应为 1–20 字节。");
            if(w.BleGattService&&(!Guid.TryParse(w.BleServiceUuid,out var svc)||!Guid.TryParse(w.BleCharacteristicUuid,out var chr)||svc==chr))error("BLE 服务与特征必须使用有效且不同的 128 位 UUID。");
        }
        foreach(var item in project.RtosObjects)
        {
            if(!Regex.IsMatch(item.Name,@"^[A-Za-z_][A-Za-z0-9_]{0,30}$")||!RtosKinds.Contains(item.Kind)||item.Length is <1 or >65535||item.ItemSize is <1 or >65535||item.InitialCount<0||item.InitialCount>item.Length)error($"FreeRTOS 对象参数不正确：{item.Name}。");
            if(item.Kind=="BinarySemaphore"&&item.InitialCount>1)error($"二值信号量 {item.Name} 的初始值只能为 0 或 1。");
            if(item.Kind=="Timer"&&item.PeriodMs is <10 or >100000000)error($"软件定时器 {item.Name} 周期应为 10–100000000 ms。");
        }
        if(project.RtosObjects.Select(o=>o.Name).Distinct().Count()!=project.RtosObjects.Count)error("FreeRTOS 对象名称重复。");
        foreach(var item in project.Components)
            if(!Regex.IsMatch(item.Name,@"^[a-zA-Z0-9_\-]+/[a-zA-Z0-9_\-]+$")||!Regex.IsMatch(item.Version,@"^[0-9a-zA-Z*~^<>=.,+\- ]{1,80}$"))error($"组件依赖格式无效：{item.Name}。");
        if(project.Components.Select(c=>c.Name).Distinct().Count()!=project.Components.Count)error("组件依赖名称重复。");
    }

    // UTF-8 octal escapes avoid C string interpolation or adjacent hexadecimal-digit ambiguity.
    private static string CString(string value)=>"\""+string.Concat(Encoding.UTF8.GetBytes(value).Select(b=>"\\"+Convert.ToString(b,8).PadLeft(3,'0')))+"\"";

    public static void RenderWifi(ProjectConfig project,Action<string> add)
    {
        var w=project.Wireless;
        bool sta=w.WifiMode is "STA" or "APSTA",ap=w.WifiMode is "AP" or "APSTA";
        if(sta)add("esp_netif_create_default_wifi_sta();");
        if(ap)add("esp_netif_create_default_wifi_ap();");
        add("wifi_init_config_t wifi_config = WIFI_INIT_CONFIG_DEFAULT();");
        add("ESP_ERROR_CHECK(esp_wifi_init(&wifi_config));");
        add($"ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_{w.WifiMode}));");
        if(sta && w.StaSsid.Length>0)
        {
            add($"wifi_config_t mx_sta = {{ .sta = {{ .ssid = {CString(w.StaSsid)}, .password = {CString(w.StaPassword)} }} }};");
            add("ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &mx_sta));");
        }
        if(ap)
        {
            add($"wifi_config_t mx_ap = {{ .ap = {{ .ssid = {CString(w.ApSsid)}, .ssid_len = {Encoding.UTF8.GetByteCount(w.ApSsid)}, .password = {CString(w.ApPassword)}, .channel = {w.ApChannel}, .max_connection = {w.ApConnections}, .authmode = {(w.ApPassword.Length==0?"WIFI_AUTH_OPEN":"WIFI_AUTH_WPA2_PSK")} }} }};");
            add("ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_AP, &mx_ap));");
        }
        add("ESP_ERROR_CHECK(esp_wifi_start());");
        if(sta&&w.StaSsid.Length>0)add("ESP_ERROR_CHECK(esp_wifi_connect());");
    }

    public static void RenderBluetooth(ProjectConfig project,IdfVersionProfile profile,ISet<string> includes,StringBuilder declarations,Action<string> add)
    {
        var w=project.Wireless;
        if(w.BluetoothMode=="Classic")
        {
            includes.UnionWith(["esp_bt.h","esp_bt_main.h","esp_gap_bt_api.h","esp_spp_api.h"]);
            declarations.AppendLine($"static void mx_spp_event(esp_spp_cb_event_t event, esp_spp_cb_param_t *param) {{ (void)param; if (event == ESP_SPP_INIT_EVT) {{ ESP_ERROR_CHECK(esp_bt_gap_set_scan_mode(ESP_BT_CONNECTABLE, ESP_BT_GENERAL_DISCOVERABLE)); ESP_ERROR_CHECK(esp_spp_start_srv(ESP_SPP_SEC_AUTHENTICATE, ESP_SPP_ROLE_SLAVE, 0, {CString(w.BluetoothName)})); }} }}");
            add("esp_bt_controller_config_t mx_bt_cfg = BT_CONTROLLER_INIT_CONFIG_DEFAULT();");
            add("ESP_ERROR_CHECK(esp_bt_controller_init(&mx_bt_cfg)); ESP_ERROR_CHECK(esp_bt_controller_enable(ESP_BT_MODE_CLASSIC_BT));");
            add("ESP_ERROR_CHECK(esp_bluedroid_init()); ESP_ERROR_CHECK(esp_bluedroid_enable());");
            if(profile.Numeric>=new Version(5,5))add($"ESP_ERROR_CHECK(esp_bt_gap_set_device_name({CString(w.BluetoothName)}));");
            else {includes.Add("esp_bt_device.h");add($"ESP_ERROR_CHECK(esp_bt_dev_set_device_name({CString(w.BluetoothName)}));");}
            add("ESP_ERROR_CHECK(esp_spp_register_callback(mx_spp_event)); esp_spp_cfg_t mx_spp_cfg = BT_SPP_DEFAULT_CONFIG(); ESP_ERROR_CHECK(esp_spp_enhanced_init(&mx_spp_cfg));");
            return;
        }
        includes.UnionWith(["nimble/nimble_port.h","nimble/nimble_port_freertos.h","host/ble_hs.h","services/gap/ble_svc_gap.h","services/gatt/ble_svc_gatt.h","string.h"]);
        if(w.BleGattService)
        {
            string Uuid(string value)=>string.Join(", ",Convert.FromHexString(Guid.Parse(value).ToString("N")).Reverse().Select(b=>$"0x{b:x2}"));
            declarations.AppendLine($"static const ble_uuid128_t mx_service_uuid = BLE_UUID128_INIT({Uuid(w.BleServiceUuid)});");
            declarations.AppendLine($"static const ble_uuid128_t mx_characteristic_uuid = BLE_UUID128_INIT({Uuid(w.BleCharacteristicUuid)});");
            declarations.AppendLine("static uint8_t mx_ble_value[64]; static uint16_t mx_ble_length;");
            declarations.AppendLine("static int mx_gatt_access(uint16_t conn, uint16_t attr, struct ble_gatt_access_ctxt *ctxt, void *arg) { (void)conn; (void)attr; (void)arg; if (ctxt->op == BLE_GATT_ACCESS_OP_READ_CHR) return os_mbuf_append(ctxt->om, mx_ble_value, mx_ble_length) == 0 ? 0 : BLE_ATT_ERR_INSUFFICIENT_RES; if (ctxt->op == BLE_GATT_ACCESS_OP_WRITE_CHR) return ble_hs_mbuf_to_flat(ctxt->om, mx_ble_value, sizeof(mx_ble_value), &mx_ble_length) == 0 ? 0 : BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN; return BLE_ATT_ERR_UNLIKELY; }");
            declarations.AppendLine("static const struct ble_gatt_chr_def mx_characteristics[] = { { .uuid = &mx_characteristic_uuid.u, .access_cb = mx_gatt_access, .flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_WRITE }, {0} };");
            declarations.AppendLine("static const struct ble_gatt_svc_def mx_services[] = { { .type = BLE_GATT_SVC_TYPE_PRIMARY, .uuid = &mx_service_uuid.u, .characteristics = mx_characteristics }, {0} };");
        }
        if(w.BleAdvertise)
        {
            declarations.AppendLine("static uint8_t mx_ble_addr_type; static void mx_ble_advertise(void);");
            declarations.AppendLine("static int mx_gap_event(struct ble_gap_event *event, void *arg) { (void)arg; if (event->type == BLE_GAP_EVENT_DISCONNECT || (event->type == BLE_GAP_EVENT_CONNECT && event->connect.status != 0)) mx_ble_advertise(); return 0; }");
            declarations.AppendLine($"static void mx_ble_advertise(void) {{ const char *name = {CString(w.BluetoothName)}; struct ble_hs_adv_fields fields = {{ .flags = BLE_HS_ADV_F_DISC_GEN | BLE_HS_ADV_F_BREDR_UNSUP, .name = (const uint8_t *)name, .name_len = (uint8_t)strlen(name), .name_is_complete = 1 }}; if (ble_gap_adv_set_fields(&fields) != 0) return; struct ble_gap_adv_params params = {{ .conn_mode = BLE_GAP_CONN_MODE_UND, .disc_mode = BLE_GAP_DISC_MODE_GEN }}; (void)ble_gap_adv_start(mx_ble_addr_type, NULL, BLE_HS_FOREVER, &params, mx_gap_event, NULL); }}");
            declarations.AppendLine("static void mx_ble_sync(void) { if (ble_hs_id_infer_auto(0, &mx_ble_addr_type) == 0) mx_ble_advertise(); }");
        }
        declarations.AppendLine("static void mx_ble_host(void *arg) { (void)arg; nimble_port_run(); nimble_port_freertos_deinit(); }");
        add("ESP_ERROR_CHECK(nimble_port_init()); ble_svc_gap_init(); ble_svc_gatt_init();");
        add($"ESP_ERROR_CHECK(ble_svc_gap_device_name_set({CString(w.BluetoothName)}) == 0 ? ESP_OK : ESP_FAIL);");
        if(w.BleGattService){add("ESP_ERROR_CHECK(ble_gatts_count_cfg(mx_services) == 0 ? ESP_OK : ESP_FAIL);");add("ESP_ERROR_CHECK(ble_gatts_add_svcs(mx_services) == 0 ? ESP_OK : ESP_FAIL);");}
        if(w.BleAdvertise)add("ble_hs_cfg.sync_cb = mx_ble_sync;");
        add("nimble_port_freertos_init(mx_ble_host);");
    }

    public static (string Header,string Type) RtosBinding(string kind)=>kind switch
    {
        "Queue"=>("freertos/queue.h","QueueHandle_t"),
        "EventGroup"=>("freertos/event_groups.h","EventGroupHandle_t"),
        "Timer"=>("freertos/timers.h","TimerHandle_t"),
        _=>("freertos/semphr.h","SemaphoreHandle_t")
    };

    public static void RenderRtos(ProjectConfig project,ISet<string> includes,StringBuilder declarations,Action<string> add)
    {
        foreach(var item in project.RtosObjects)
        {
            var (header,type)=RtosBinding(item.Kind);includes.Add(header);
            string handle="mx_rtos_"+item.Name;
            declarations.AppendLine($"{type} {handle};");
            if(item.Kind=="Timer")declarations.AppendLine($"__attribute__((weak)) void esp32mx_timer_{item.Name}(TimerHandle_t timer) {{ (void)timer; }}");
            string create=item.Kind switch
            {
                "Queue"=>$"xQueueCreate({item.Length}, {item.ItemSize})",
                "BinarySemaphore"=>"xSemaphoreCreateBinary()",
                "CountingSemaphore"=>$"xSemaphoreCreateCounting({item.Length}, {item.InitialCount})",
                "Mutex"=>"xSemaphoreCreateMutex()",
                "RecursiveMutex"=>"xSemaphoreCreateRecursiveMutex()",
                "Timer"=>$"xTimerCreate(\"{item.Name}\", pdMS_TO_TICKS({item.PeriodMs}), {(item.AutoReload?"pdTRUE":"pdFALSE")}, NULL, esp32mx_timer_{item.Name})",
                _=>"xEventGroupCreate()"
            };
            add($"{handle} = {create};");add($"ESP_ERROR_CHECK({handle} ? ESP_OK : ESP_ERR_NO_MEM);");
            if(item.Kind=="BinarySemaphore"&&item.InitialCount>0)add($"xSemaphoreGive({handle});");
            if(item.Kind=="Timer"&&item.StartImmediately)add($"ESP_ERROR_CHECK(xTimerStart({handle}, 0) == pdPASS ? ESP_OK : ESP_FAIL);");
        }
    }

    public static void RenderPower(ProjectConfig project,IdfVersionProfile profile,ISet<string> includes,StringBuilder declarations,Action<string> add)
    {
        var p=project.Power;
        if(p.MipiLdoChannel>=1&&ConfigValidator.EffectivePeripherals(project).Any(a=>a.Kind is "MIPI_CSI" or "MIPI_DSI"))
        {
            includes.Add("esp_ldo_regulator.h");declarations.AppendLine("static esp_ldo_channel_handle_t mx_mipi_ldo;");
            add($"esp_ldo_channel_config_t mx_mipi_ldo_cfg = {{ .chan_id = {p.MipiLdoChannel}, .voltage_mv = {p.MipiLdoVoltageMv} }}; ESP_ERROR_CHECK(esp_ldo_acquire_channel(&mx_mipi_ldo_cfg, &mx_mipi_ldo));");
        }
        if(p.DynamicFrequency)
        {
            includes.Add("esp_pm.h");
            add($"esp_pm_config_t mx_pm = {{ .max_freq_mhz = {project.CpuFrequencyMHz}, .min_freq_mhz = {p.MinimumMHz}, .light_sleep_enable = {(p.AutomaticLightSleep?1:0)} }};");
            add("ESP_ERROR_CHECK(esp_pm_configure(&mx_pm));");
        }
        if(p.SleepMode=="None")return;
        includes.Add("esp_sleep.h");
        declarations.AppendLine("void esp32mx_enter_sleep(void)\n{");
        if(p.WakeupMicroseconds>0)declarations.AppendLine($"    ESP_ERROR_CHECK(esp_sleep_enable_timer_wakeup({p.WakeupMicroseconds}ULL));");
        if(p.SleepMode=="Deep"&&HasUlpWake(project))declarations.AppendLine("    ESP_ERROR_CHECK(esp_sleep_enable_ulp_wakeup());");
        if(p.WakeupGpio>=0)
        {
            if(p.SleepMode=="Light")
            {
                declarations.AppendLine($"    ESP_ERROR_CHECK(gpio_wakeup_enable({p.WakeupGpio}, GPIO_INTR_{(p.WakeOnHigh?"HIGH":"LOW")}_LEVEL));");
                declarations.AppendLine("    ESP_ERROR_CHECK(esp_sleep_enable_gpio_wakeup());");
            }
            else if(Ext1Wake(project,p.WakeupGpio))
            {
                string level=p.WakeOnHigh?"ANY_HIGH":project.Target=="esp32"?"ALL_LOW":"ANY_LOW";
                declarations.AppendLine($"    ESP_ERROR_CHECK(esp_sleep_enable_ext1_wakeup_io(1ULL << {p.WakeupGpio}, ESP_EXT1_WAKEUP_{level}));");
            }
            else
            {
                string api=profile.IsSixOrNewer?"esp_sleep_enable_gpio_wakeup_on_hp_periph_powerdown":"esp_deep_sleep_enable_gpio_wakeup";
                declarations.AppendLine($"    ESP_ERROR_CHECK({api}(1ULL << {p.WakeupGpio}, ESP_GPIO_WAKEUP_GPIO_{(p.WakeOnHigh?"HIGH":"LOW")}));");
            }
        }
        declarations.AppendLine(p.SleepMode=="Deep"?"    esp_deep_sleep_start();":"    ESP_ERROR_CHECK(esp_light_sleep_start());");
        declarations.AppendLine("}");
    }
}
