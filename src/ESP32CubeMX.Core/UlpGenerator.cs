using System.Text;

namespace ESP32CubeMX.Core;

internal static class UlpGenerator
{
    public static string Source(ProjectConfig project,PeripheralConfig ulp)
    {
        string architecture=PeripheralCatalog.UlpArchitecture(project.Target);
        int wake=ConfigValidator.Number(ulp,"WakeEvery",0);
        if(architecture=="FSM")
        {
            string wakeCode=wake==0?"":"    sub r1, r0, "+wake+"\n    jump mx_wake, eq\n";
            string wakeFunction=wake==0?"":"mx_wake:\n    move r0, 0\n    st r0, r3, 0\n    wake\n    halt\n";
            return ".bss\n.global mx_lp_counter\nmx_lp_counter: .long 0\n.text\n.global entry\nentry:\n    move r3, mx_lp_counter\n    ld r0, r3, 0\n    add r0, r0, 1\n    st r0, r3, 0\n"+wakeCode+"    halt\n"+wakeFunction;
        }
        string prefix=architecture=="LP_CORE"?"ulp_lp_core":"ulp_riscv";
        return $"#include <stdint.h>\n#include \"{prefix}_utils.h\"\n\nvolatile uint32_t mx_lp_counter;\nvoid esp32mx_ulp_step(void);\n\nint main(void)\n{{\n    ++mx_lp_counter;\n    esp32mx_ulp_step();\n"+(wake>0?$"    if (mx_lp_counter >= {wake}) {{ mx_lp_counter = 0; {prefix}_wakeup_main_processor(); }}\n":"")+"    return 0;\n}\n";
    }

    public static void Render(ProjectConfig project,PeripheralConfig p,ISet<string> includes,StringBuilder declarations,Action<string> add)
    {
        string architecture=PeripheralCatalog.UlpArchitecture(project.Target);
        int period=ConfigValidator.Number(p,"PeriodUs",100000);
        includes.Add("esp_sleep.h");includes.Add("ulp_esp32mx.h");includes.Add(architecture switch {"LP_CORE"=>"ulp_lp_core.h","RISCV"=>"ulp_riscv.h",_=>"ulp.h"});
        if(architecture=="FSM")includes.Add("soc/rtc_periph.h");
        declarations.AppendLine("extern const uint8_t mx_ulp_bin_start[] asm(\"_binary_ulp_esp32mx_bin_start\");\nextern const uint8_t mx_ulp_bin_end[] asm(\"_binary_ulp_esp32mx_bin_end\");");
        add("if (esp_sleep_get_wakeup_cause() != ESP_SLEEP_WAKEUP_ULP) {");
        switch(architecture)
        {
            case "LP_CORE":
                add("    ESP_ERROR_CHECK(ulp_lp_core_load_binary(mx_ulp_bin_start, mx_ulp_bin_end - mx_ulp_bin_start));");
                add($"    ulp_lp_core_cfg_t lp_cfg = {{ .wakeup_source = ULP_LP_CORE_WAKEUP_SOURCE_LP_TIMER, .lp_timer_sleep_duration_us = {period} }}; ESP_ERROR_CHECK(ulp_lp_core_run(&lp_cfg));");break;
            case "RISCV":
                add("    ESP_ERROR_CHECK(ulp_riscv_load_binary(mx_ulp_bin_start, mx_ulp_bin_end - mx_ulp_bin_start));");
                add($"    ESP_ERROR_CHECK(ulp_set_wakeup_period(0, {period})); ESP_ERROR_CHECK(ulp_riscv_run());");break;
            default:
                add("    ESP_ERROR_CHECK(ulp_load_binary(0, mx_ulp_bin_start, (mx_ulp_bin_end - mx_ulp_bin_start) / sizeof(uint32_t)));");
                add($"    ESP_ERROR_CHECK(ulp_set_wakeup_period(0, {period})); ESP_ERROR_CHECK(ulp_run(&ulp_entry - RTC_SLOW_MEM));");break;
        }
        add("}");
    }
}
