using System.Text;

namespace ESP32CubeMX.Core;

public static class Stm32RtosGenerator
{
    public static string Config(Stm32MigrationResult plan)
    {
        long heap=plan.Tasks.Sum(t=>(long)t.StackWords*4+512)+12288;
        if(heap>100000)throw new InvalidOperationException("迁移任务栈与 FreeRTOS 堆超出 STM32F407 RAM，请先缩减栈或任务数。");
        return """
            /* Generated FreeRTOS configuration / 自动生成的 FreeRTOS 配置 */
            #pragma once
            #include <stdint.h>
            #include "stm32f4xx.h"
            #define configUSE_PREEMPTION 1
            #define configUSE_TIME_SLICING 1
            #define configCPU_CLOCK_HZ (SystemCoreClock)
            #define configTICK_RATE_HZ 1000
            #define configMAX_PRIORITIES 25
            #define configMINIMAL_STACK_SIZE 128
            #define configMAX_TASK_NAME_LEN 32
            #define configUSE_16_BIT_TICKS 0
            #define configIDLE_SHOULD_YIELD 1
            #define configUSE_MUTEXES 1
            #define configUSE_COUNTING_SEMAPHORES 1
            #define configUSE_RECURSIVE_MUTEXES 1
            #define configUSE_IDLE_HOOK 0
            #define configUSE_TICK_HOOK 0
            #define configCHECK_FOR_STACK_OVERFLOW 0
            #define configUSE_MALLOC_FAILED_HOOK 0
            #define configSUPPORT_DYNAMIC_ALLOCATION 1
            #define configSUPPORT_STATIC_ALLOCATION 0
            #define configUSE_TIMERS 0
            #define configPRIO_BITS 4
            #define configLIBRARY_LOWEST_INTERRUPT_PRIORITY 15
            #define configLIBRARY_MAX_SYSCALL_INTERRUPT_PRIORITY 5
            #define configKERNEL_INTERRUPT_PRIORITY (15 << (8 - configPRIO_BITS))
            #define configMAX_SYSCALL_INTERRUPT_PRIORITY (5 << (8 - configPRIO_BITS))
            #define INCLUDE_vTaskDelay 1
            #define INCLUDE_vTaskDelayUntil 1
            #define INCLUDE_xTaskGetSchedulerState 1
            #define INCLUDE_uxTaskGetStackHighWaterMark 1
            #define INCLUDE_vTaskDelete 1
            #define vPortSVCHandler SVC_Handler
            #define xPortPendSVHandler PendSV_Handler
            #define configASSERT(x) do { if (!(x)) { __disable_irq(); for (;;) {} } } while (0)
            """+"\n#define configTOTAL_HEAP_SIZE "+Math.Max(16384,heap)+"u\n";
    }

    public static string Render(Stm32MigrationResult plan,string local,string logic,string init,bool firmware)
    {
        var source=new StringBuilder("""
            extern void xPortSysTickHandler(void);
            void SysTick_Handler(void)
            {
                HAL_IncTick();
                if (xTaskGetSchedulerState() != taskSCHEDULER_NOT_STARTED) xPortSysTickHandler();
            }
            """+"\n");
        foreach(var task in plan.Tasks)
        {
            string name=task.Name;
            source.AppendLine($"__attribute__((weak)) void mx_task_{name}_step(void *arg) {{ (void)arg; }}");
            source.AppendLine($"static void mx_task_{name}(void *arg)\n{{\n    TickType_t previous = xTaskGetTickCount();\n    for (;;) {{ mx_task_{name}_step(arg); vTaskDelayUntil(&previous, pdMS_TO_TICKS({task.PeriodMs})); }}\n}}");
        }
        source.AppendLine("static void mx_application(void *arg)\n{\n    (void)arg;\n"+local+(firmware?"    mx_logic_reset();\n":""));
        source.AppendLine("    /* USER CODE BEGIN BeforeLoop */\n    /* USER CODE END BeforeLoop */\n    for (;;) {\n"+logic+"        /* USER CODE BEGIN Application */\n        /* USER CODE END Application */\n        vTaskDelay(1);\n    }\n}");
        source.AppendLine("int main(void)\n{\n    HAL_Init(); configure_clock();\n"+init);
        foreach(var task in plan.Tasks)source.AppendLine($"    if (xTaskCreate(mx_task_{task.Name}, \"{task.Name}\", {task.StackWords}, NULL, {task.Priority}, NULL) != pdPASS) Error_Handler();");
        source.AppendLine("    if (xTaskCreate(mx_application, \"mx_application\", 1024, NULL, 5, NULL) != pdPASS) Error_Handler();\n    vTaskStartScheduler(); Error_Handler();\n    return 0;\n}");
        return source.ToString();
    }

    public const string CMake="""
        if(NOT MX_FREERTOS_PATH)
          message(FATAL_ERROR "Set MX_FREERTOS_PATH to FreeRTOS-Kernel (ARM_CM4F port).")
        endif()
        set(FRT "@D@{MX_FREERTOS_PATH}")
        target_sources(mx_stm32.elf PRIVATE
          "@D@{FRT}/tasks.c" "@D@{FRT}/queue.c" "@D@{FRT}/list.c"
          "@D@{FRT}/portable/GCC/ARM_CM4F/port.c" "@D@{FRT}/portable/MemMang/heap_4.c")
        target_include_directories(mx_stm32.elf PRIVATE
          "@D@{CMAKE_CURRENT_SOURCE_DIR}" "@D@{FRT}/include" "@D@{FRT}/portable/GCC/ARM_CM4F")
        target_compile_definitions(mx_stm32.elf PRIVATE MX_USE_FREERTOS=1)
        """;
}
