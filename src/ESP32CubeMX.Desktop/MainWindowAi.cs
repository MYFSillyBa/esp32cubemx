using System.Text.Json.Nodes;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private AiChatWindow? aiWindow;
    internal event Func<MainWindow,Task>? AiSettingsRequested;

    internal Task RequestAiSettingsAsync()=>InvokeAction(AiSettingsRequested);
    internal bool IsAiBusy=>aiWindow?.IsBusy==true;
    private Task StopAiAsync()=>aiWindow?.StopAndWaitAsync()??Task.CompletedTask;

    private Task OpenAiChatAsync()
    {
        if(aiWindow is not null)
        {
            if(!aiWindow.IsVisible)aiWindow.Show(this);
            aiWindow.Activate();return Task.CompletedTask;
        }
        var window=new AiChatWindow(this);
        aiWindow=window;
        window.Closed+=(_,_)=>aiWindow=null;
        window.Show(this);
        return Task.CompletedTask;
    }

    internal async Task<AiProjectResult> ExecuteAiToolAsync(AiToolCall call,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(call.Name=="workspace_action")return await ExecuteAiWorkspaceActionAsync(call.Arguments,token);
        if(call.Name=="design_firmware")
        {
            if(!hasProject)return new(false,"请先创建或打开工程。");
            var args=JsonNode.Parse(call.Arguments)?.AsObject()??throw new ArgumentException("业务生成参数无效。");
            if(args.Any(p=>p.Key is not ("requirement" or "compile" or "staticCheck")))return new(false,"未知业务生成参数。");
            string requirement=args["requirement"]?.GetValue<string>()??"";
            engineeringTabs.SelectedIndex=6;NavigateAiPage("engineering");
            var design=await RunFirmwareDesignAsync(requirement,args["compile"]?.GetValue<bool>()??true,args["staticCheck"]?.GetValue<bool>()??false,token);
            return new(design.Succeeded,design.Succeeded?"业务程序已生成并通过选定验证。":"候选程序验证未通过。",new{design.Attempts,design.Build,design.StaticAnalysis,simulation=design.Simulation?.Scenarios.Select(s=>new{s.Name,s.Passed,s.Assertions,s.Jobs,s.Detail})});
        }
        if(call.Name=="simulate_firmware"&&hasProject)
        {
            engineeringTabs.SelectedIndex=3;NavigateAiPage("engineering");
            string before=SerializeProject();var copy=System.Text.Json.JsonSerializer.Deserialize<ProjectConfig>(before)!;
            lastSimulation=await EngineeringOperation(t=>Task.Run(()=>FirmwareSimulation.Run(copy,t),t),token);
            simulationProjectSnapshot=before;DrawEngineeringPage();
            return new(lastSimulation.Passed,$"软件仿真 {lastSimulation.Scenarios.Count(s=>s.Passed)}/{lastSimulation.Scenarios.Count} 通过。",new{lastSimulation.HasUnsimulatedExtension,scenarios=lastSimulation.Scenarios.Select(s=>new{s.Name,s.Passed,s.Assertions,s.Jobs,s.Detail})});
        }
        var result=AiProjectTools.Execute(call.Name,call.Arguments,hasProject?project:null);
        if(result.ChangedProject is not { } changed)return result;
        if(call.Name=="create_project")
        {
            if(hasProject&&dirty&&!await ConfirmAsync("AI 新建工程","当前工程修改尚未保存。是否继续创建新工程？"))
                return new(false,"用户取消了创建新工程。");
            token.ThrowIfCancellationRequested();
            StartProjectConfig(changed);
        }
        else
        {
            project=changed;
            MarkChanged();
            RefreshAll();
            ShowAiConfigurationChange(JsonNode.Parse(call.Arguments)!.AsObject());
        }
        SetStatus("AI · "+result.Message);
        return result;
    }

    private void ShowAiConfigurationChange(JsonObject args)
    {
        if(args["peripherals"] is JsonArray {Count:>0} items&&items[^1] is JsonObject peripheral)
        {
            string? instance=peripheral["instance"]?.GetValue<string>();
            var configured=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
            if(configured is not null)
            {
                activeResource=configured.Kind;activeInstance=configured.Instance;
                var parameters=peripheral["parameters"] as JsonObject;
                activePeripheralSection=parameters?.Any(p=>IsDmaParameter(configured.Kind,p.Key))==true?1:
                    parameters?.ContainsKey("InterruptPriority")==true?2:0;
            }
            inspectorTabs.SelectedIndex=1;SelectWorkspace(0);DrawPeripherals();DrawPins();
        }
        else if(args["pins"] is not null||args["autoReassign"] is not null)NavigateAiPage("pins");
        else if(args["power"] is not null)NavigateAiPage("power");
        else if(args["watchdog"] is not null||args["options"]?["gpioInterruptPriority"] is not null)NavigateAiPage("dma");
        else if(args["wireless"] is not null||args["options"]?["enableWifi"] is not null||args["options"]?["enableBluetooth"] is not null)NavigateAiPage("wireless");
        else if(args["tasks"] is not null||args["rtosObjects"] is not null)NavigateAiPage("rtos");
        else if(args["partitions"] is not null)NavigateAiPage("partitions");
        else if(args["components"] is not null)NavigateAiPage("components");
        else if(args["boardDevices"] is not null||args["applicationActions"] is not null){engineeringTabs.SelectedIndex=1;NavigateAiPage("engineering");}
        else if(args["kconfig"] is not null||args["removeKconfig"] is not null)NavigateAiPage("sdk");
        else if(args["options"]?["cpuFrequencyMHz"] is not null)NavigateAiPage("clock");
        else if(args["options"] is not null)NavigateAiPage("project");
    }

    private async Task<AiProjectResult> ExecuteAiWorkspaceActionAsync(string arguments,CancellationToken token)
    {
        var args=JsonNode.Parse(arguments) as JsonObject??throw new ArgumentException("工作台参数应为对象。");
        if(args.Any(p=>p.Key is not ("action" or "page")))return new(false,"不支持该工作台操作参数。");
        string? action=args["action"]?.GetValue<string>();
        if(action=="open")
            return await Open()?new(true,"已打开工程。",AiProjectTools.Describe(project)):new(false,"已取消打开工程。");
        if(action=="installSdk")
        {
            string? version=hasProject?SdkRunner.ReadVersion(project.SdkPath):null;
            string? installed=await EspIdfSetupDialog.InstallAsync(this,version??EspIdfInstaller.DefaultIdfVersion,hasProject?project.Target:null);
            if(installed is null)return new(false,"SDK 安装未完成。");
            token.ThrowIfCancellationRequested();
            if(hasProject){project.SdkPath=installed;MarkChanged();RefreshAll();NavigateAiPage("project");}
            return new(true,"ESP-IDF 安装完成。",new{path=installed,version=SdkRunner.ReadVersion(installed)});
        }
        if(!hasProject)return new(false,"请先创建或打开工程。");
        switch(action)
        {
            case "validate":
                var diagnostics=ConfigValidator.Validate(project);
                Validate();NavigateAiPage("diagnostics");
                return new(true,$"检查完成，{diagnostics.Count(d=>d.Severity=="错误")} 项错误，{diagnostics.Count(d=>d.Severity=="警告")} 项警告。",diagnostics);
            case "preview":
                NavigateAiPage("code");
                return new(previewContents.Count>0,previewContents.Count>0?"已打开代码预览。":"当前配置无法预览，请先检查错误。",previewContents.Keys.ToArray());
            case "generate":
                if(ConfigValidator.Validate(project).Any(d=>d.Severity=="错误"))return new(false,"配置检查存在错误，无法生成代码。",ConfigValidator.Validate(project));
                await Generate();
                return generatedDirectory is not null&&File.Exists(Path.Combine(generatedDirectory,"project.espmx"))?new(true,"工程代码已生成。",new{directory=generatedDirectory}):new(false,"已取消生成工程。");
            case "build":
                engineeringTabs.SelectedIndex=2;NavigateAiPage("engineering");
                var build=await BuildEngineeringAsync(token);
                return new(build?.Succeeded==true,build?.Succeeded==true?"编译成功。":"编译未成功。",build);
            case "staticCheck":
                engineeringTabs.SelectedIndex=2;NavigateAiPage("engineering");
                var analysis=await StaticEngineeringAsync(token);
                return new(analysis.Completed,analysis.Message,analysis);
            case "save":
                await SaveProjectAsync();
                return projectFile is not null&&!dirty&&File.Exists(projectFile)?new(true,"工程已保存。",new{path=projectFile}):new(false,"已取消保存工程。");
            case "exportPinout":
                var path=await ExportPinout();
                return path is not null?new(true,"物理引脚清单已导出。",new{path}):new(false,"已取消导出引脚清单。");
            case "undo":
                if(undoHistory.Count==0)return new(false,"没有可撤销的操作。");
                RestoreHistory(undoHistory,redoHistory);
                return new(true,"已撤销上一次配置。",AiProjectTools.Describe(project));
            case "redo":
                if(redoHistory.Count==0)return new(false,"没有可重做的操作。");
                RestoreHistory(redoHistory,undoHistory);
                return new(true,"已重做配置。",AiProjectTools.Describe(project));
            case "navigate":
                return NavigateAiPage(args["page"]?.GetValue<string>())?new(true,"已切换到指定页面。"):new(false,"未知工作台页面。");
            default:
                return new(false,"不支持该工作台操作。");
        }
    }

    private bool NavigateAiPage(string? page)
    {
        switch(page)
        {
            case "pins":inspectorTabs.SelectedIndex=0;SelectWorkspace(0);break;
            case "peripherals":inspectorTabs.SelectedIndex=1;SelectWorkspace(0);break;
            case "rtos":inspectorTabs.SelectedIndex=2;SelectWorkspace(0);break;
            case "clock":SelectWorkspace(1);break;
            case "project":managerTabs.SelectedIndex=0;SelectWorkspace(2);break;
            case "partitions":managerTabs.SelectedIndex=1;SelectWorkspace(2);break;
            case "code":managerTabs.SelectedIndex=2;SelectWorkspace(2);break;
            case "sdk":managerTabs.SelectedIndex=3;SelectWorkspace(2);break;
            case "wireless":managerTabs.SelectedIndex=4;SelectWorkspace(2);break;
            case "pinOverview":toolTabs.SelectedIndex=0;SelectWorkspace(3);break;
            case "diagnostics":toolTabs.SelectedIndex=1;SelectWorkspace(3);break;
            case "database":toolTabs.SelectedIndex=2;SelectWorkspace(3);break;
            case "dma":toolTabs.SelectedIndex=3;SelectWorkspace(3);break;
            case "power":SelectWorkspace(4);break;
            case "components":SelectWorkspace(5);break;
            case "engineering":SelectWorkspace(6);break;
            default:return false;
        }
        return true;
    }
}
