using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ESP32CubeMX.Core;

public sealed record TaskTimingResult(string Name,int Core,long PeriodUs,long DeadlineUs,long ExecutionUs,long? ResponseUs,double Utilization,string State,string Detail);
public sealed record TraceMeasurement(string Task,long Count,long MaxExecutionUs,long MaxResponseUs,long MaxJitterUs,long DeadlineMisses,int StackWatermark);
public sealed record TraceFileResult(string Sha256,IReadOnlyList<TraceMeasurement> Tasks);

public static class RtosTiming
{
    public static IEnumerable<Diagnostic> Validate(ProjectConfig project)
    {
        int tickHz=project.Kconfig.TryGetValue("CONFIG_FREERTOS_HZ",out string? hz)&&int.TryParse(hz,out int n)&&n>0?n:100;
        foreach(var task in project.Tasks)
        {
            if(task.PeriodMs<0||task.DeadlineMs<0||task.WorstExecutionUs<0||task.BlockingUs<0||task.ReleaseJitterUs<0||task.PeriodMs>3600000||task.DeadlineMs>3600000)
                yield return new("错误",$"任务 {task.Name} 的时序参数超出范围。","RTOS 时序");
            if(task.PeriodMs==0&&(task.DeadlineMs>0||task.WorstExecutionUs>0))yield return new("错误",$"任务 {task.Name} 配置时序时需要执行周期。","RTOS 时序");
            if(task.PeriodMs>0&&(long)task.PeriodMs*tickHz%1000!=0)
                yield return new("警告",$"任务 {task.Name} 周期与 {tickHz} Hz RTOS tick 不整除，实际定时向上取整，请检查截止时间及 SDK tick 配置。","RTOS 时序");
        }
        if(project.Verification.InterruptBudgetUs<0)yield return new("错误","中断干扰预算不能为负数。","RTOS 时序");
    }

    public static IReadOnlyList<TaskTimingResult> Analyze(ProjectConfig project)
    {
        var tasks=project.Tasks.Where(t=>t.PeriodMs>0).ToArray();
        int cores=ChipCatalog.Get(project.Target).CoreCount;
        var results=new List<TaskTimingResult>();
        foreach(var task in tasks)
        {
            long period=(long)task.PeriodMs*1000,deadline=(long)(task.DeadlineMs>0?task.DeadlineMs:task.PeriodMs)*1000;
            long execution=task.WorstExecutionUs;
            int core=cores==1?0:task.Core;
            double utilization=(double)execution/period;
            var conflicts=tasks.Where(t=>!ReferenceEquals(t,task)&&(cores==1||t.Core<0||t.Core==core)&&t.Priority>=task.Priority).ToArray();
            bool unmodeled=project.Tasks.Any(t=>!ReferenceEquals(t,task)&&t.PeriodMs<=0&&t.Priority>=task.Priority&&(cores==1||t.Core<0||t.Core==core));
            bool unknown=execution<=0||core<0||deadline>period||unmodeled||conflicts.Any(t=>t.WorstExecutionUs<=0||cores>1&&t.Core<0);
            if(unknown)
            {
                results.Add(new(task.Name,core,period,deadline,execution,null,utilization,"待测","需确认 WCET、固定核亲和性、同核干扰任务及不大于周期的截止时间。"));continue;
            }
            long baseline=execution+task.BlockingUs+project.Verification.InterruptBudgetUs;
            long response=baseline;
            bool stable=false;
            for(int i=0;i<100;i++)
            {
                long next=baseline;
                foreach(var other in conflicts)
                {
                    long interval=(long)other.PeriodMs*1000;
                    long occurrences=(response+other.ReleaseJitterUs+interval-1)/interval;
                    if(occurrences>1000000){next=deadline+1;break;}
                    next+=occurrences*other.WorstExecutionUs;
                    if(next>deadline+period){break;}
                }
                if(next==response){stable=true;break;}
                response=next;
                if(response>deadline)break;
            }
            bool feasible=stable&&response<=deadline;
            results.Add(new(task.Name,core,period,deadline,execution,response,utilization,feasible?"估算可调度":"可能超期",
                "固定优先级、周期性任务模型，同优先级按最坏干扰估计；阻塞和中断预算由用户提供。"));
        }
        return results;
    }

    public static TraceFileResult ReadTrace(string path)
    {
        var rows=new List<TraceMeasurement>();
        using var stream=File.OpenRead(path);
        string hash=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position=0;
        using var reader=new StreamReader(stream);
        string? header=reader.ReadLine();
        if(header?.Trim()!="Task,Count,MaxExecutionUs,MaxResponseUs,MaxJitterUs,DeadlineMisses,StackWatermark")
            throw new InvalidDataException("时序 CSV 列应为 Task,Count,MaxExecutionUs,MaxResponseUs,MaxJitterUs,DeadlineMisses,StackWatermark。");
        while(reader.ReadLine() is string line)
        {
            string[] fields=line.Split(',');
            if(fields.Length!=7||fields[0].Length==0||fields.Skip(1).Any(v=>!long.TryParse(v,NumberStyles.Integer,CultureInfo.InvariantCulture,out long n)||n<0))
                throw new InvalidDataException("时序 CSV 数据格式无效。");
            rows.Add(new(fields[0],long.Parse(fields[1]),long.Parse(fields[2]),long.Parse(fields[3]),long.Parse(fields[4]),long.Parse(fields[5]),int.Parse(fields[6])));
        }
        return new(hash,rows);
    }

    public static (string Header,string Source) Render(ProjectConfig project)
    {
        var periodic=project.Tasks.Where(t=>t.PeriodMs>0).ToArray();
        string header="""
            #pragma once
            #include <stdint.h>
            #include <stddef.h>
            #include <stdbool.h>
            typedef struct {
                uint64_t count;
                int64_t max_execution_us;
                int64_t max_response_us;
                int64_t max_jitter_us;
                uint64_t deadline_misses;
                uint32_t stack_watermark;
            } mx_task_timing_t;
            void esp32mx_timing_record(size_t index, int64_t release, int64_t start, int64_t finish, uint32_t stack_watermark);
            bool esp32mx_timing_get(size_t index, mx_task_timing_t *out);
            const char *esp32mx_timing_name(size_t index);
            size_t esp32mx_timing_count(void);
            """+"\n";
        var code=new StringBuilder("#include \"esp32mx_timing.h\"\n#include \"freertos/FreeRTOS.h\"\n#include \"freertos/task.h\"\n\n");
        code.AppendLine($"static mx_task_timing_t metrics[{Math.Max(1,periodic.Length)}];");
        code.AppendLine("static portMUX_TYPE metrics_lock = portMUX_INITIALIZER_UNLOCKED;");
        code.AppendLine("static const char *names[] = { "+string.Join(", ",periodic.Length>0?periodic.Select(t=>"\""+t.Name+"\""):["\"\""])+" };");
        code.AppendLine("static const int64_t deadlines[] = { "+string.Join(", ",periodic.Length>0?periodic.Select(t=>((long)(t.DeadlineMs>0?t.DeadlineMs:t.PeriodMs)*1000).ToString()):["0"])+" };");
        code.AppendLine($"size_t esp32mx_timing_count(void) {{ return {periodic.Length}; }}");
        code.AppendLine("""
            const char *esp32mx_timing_name(size_t index) { return index < esp32mx_timing_count() ? names[index] : NULL; }
            bool esp32mx_timing_get(size_t index, mx_task_timing_t *out)
            {
                if (index >= esp32mx_timing_count() || out == NULL) return false;
                taskENTER_CRITICAL(&metrics_lock); *out = metrics[index]; taskEXIT_CRITICAL(&metrics_lock);
                return true;
            }
            void esp32mx_timing_record(size_t index, int64_t release, int64_t start, int64_t finish, uint32_t stack_watermark)
            {
                if (index >= esp32mx_timing_count()) return;
                int64_t execution = finish - start, response = finish - release, jitter = start - release;
                if (jitter < 0) jitter = -jitter;
                taskENTER_CRITICAL(&metrics_lock);
                mx_task_timing_t *m = &metrics[index];
                m->count++;
                if (execution > m->max_execution_us) m->max_execution_us = execution;
                if (response > m->max_response_us) m->max_response_us = response;
                if (jitter > m->max_jitter_us) m->max_jitter_us = jitter;
                if (response > deadlines[index]) m->deadline_misses++;
                if (m->stack_watermark == 0 || stack_watermark < m->stack_watermark) m->stack_watermark = stack_watermark;
                taskEXIT_CRITICAL(&metrics_lock);
            }
            """);
        return (header,code.ToString());
    }

    public static string RenderTask(TaskConfig task,int index)=>$$"""
        __attribute__((weak)) void mx_task_{{task.Name}}_step(void *arg) { (void)arg; }
        void mx_task_{{task.Name}}(void *arg)
        {
            TickType_t last = xTaskGetTickCount();
            const TickType_t period = (TickType_t)((UINT64_C({{task.PeriodMs}}) * configTICK_RATE_HZ + 999) / 1000);
            int64_t release = esp_timer_get_time();
            for (;;) {
                int64_t start = esp_timer_get_time();
                mx_task_{{task.Name}}_step(arg);
                esp32mx_timing_record({{index}}, release, start, esp_timer_get_time(), uxTaskGetStackHighWaterMark(NULL));
                release += INT64_C({{(long)task.PeriodMs*1000}});
                vTaskDelayUntil(&last, period);
            }
        }
        """;
}
