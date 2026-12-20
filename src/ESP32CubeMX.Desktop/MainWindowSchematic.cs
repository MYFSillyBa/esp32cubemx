using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private bool schematicSyncRunning;

    private async Task ImportFromEasyEdaAsync()
    {
        if (schematicSyncRunning) return;
        if (hasProject && IsDirty && !await ConfirmAsync("从嘉立创EDA导入", "当前工程有未保存的修改。导入将新建工程，是否继续？")) return;
        SchematicSnapshot? snapshot = await ReceiveSchematicSnapshotAsync();
        if (snapshot is not null) await ShowFirstImportAsync(snapshot);
    }

    private async Task UpdateFromEasyEdaAsync()
    {
        if (schematicSyncRunning) return;
        if (!hasProject || project.SchematicSync is null)
        {
            await ConfirmAsync("未关联嘉立创EDA", "当前工程不是通过“从嘉立创EDA导入”创建的，因此没有可更新的来源。\n请先在欢迎页用“从嘉立创EDA导入”新建工程。");
            return;
        }
        SchematicSyncState state = project.SchematicSync;
        SchematicSnapshot? snapshot = await ReceiveSchematicSnapshotAsync();
        if (snapshot is null) return;
        if (!string.Equals(snapshot.ProjectId, state.ProjectId, StringComparison.Ordinal))
        {
            await ConfirmAsync("嘉立创EDA工程不匹配", "当前嘉立创EDA中读取到的工程与上次同步的工程不是同一个。\n请打开原工程后重试，或从欢迎页重新导入。");
            return;
        }
        SchematicRecognitionResult candidates = SchematicRecognizer.Recognize(snapshot);
        SchematicControllerCandidate? controller = candidates.Controllers.FirstOrDefault(c =>
            c.Reference.Equals(state.ControllerRef, StringComparison.OrdinalIgnoreCase) && c.Target == state.Target && c.PackageId == state.PackageId);
        if (controller is null)
        {
            await ConfirmAsync("主控资料已变化", $"未在最新原理图中找到上次选择的主控 {state.ControllerRef}（{state.Target} / {state.PackageId}）。\n请确认主控型号和封装没有改动，或从欢迎页重新导入。");
            return;
        }
        SchematicRecognitionResult recognition = SchematicRecognizer.Recognize(snapshot, controller);
        SchematicUpdatePlan plan = SchematicSyncPlanner.PlanUpdate(project, recognition);
        if (plan.Changes.Count == 0)
        {
            SetStatus("从嘉立创读取成功，没有需要应用的配置变化。");
            return;
        }
        var dialog = new SchematicImportWindow(snapshot, recognition, plan);
        if (await dialog.ShowDialog<bool>(this) != true) return;
        ProjectConfig next = SchematicSyncPlanner.ApplyUpdate(project, plan, dialog.SelectedChangeIds);
        HashSet<string> previousErrors = ConfigValidator.Validate(project).Where(d => d.Severity == "错误").Select(d => d.Message).ToHashSet();
        Diagnostic[] newErrors = ConfigValidator.Validate(next).Where(d => d.Severity == "错误" && !previousErrors.Contains(d.Message)).ToArray();
        if (newErrors.Length > 0)
        {
            string message = "应用后会出现以下新的配置错误：\n" + string.Join("\n", newErrors.Select(e => "• " + e.Message))
                + "\n\n仍要应用吗？应用后可在工作台修正，也可以点“撤销”恢复。";
            if (!await ConfirmAsync("同步结果需要检查", message)) return;
        }
        project = next;
        MarkChanged();
        RefreshAll();
        SetStatus("已从嘉立创EDA更新配置 · 可以撤销");
    }

    private async Task ImportSnapshotFileAsync()
    {
        if (schematicSyncRunning) return;
        if (hasProject && IsDirty && !await ConfirmAsync("导入原理图快照", "当前工程有未保存的修改。导入将新建工程，是否继续？")) return;
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "导入原理图快照 JSON",
            FileTypeFilter = [new("原理图快照 JSON") { Patterns = ["*.json"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
        SchematicSnapshot snapshot;
        try { snapshot = SchematicSnapshotReader.Parse(await File.ReadAllTextAsync(path)); }
        catch (Exception error) { await ConfirmAsync("无法读取原理图快照", error.Message); return; }
        await ShowFirstImportAsync(snapshot);
    }

    private async Task<SchematicSnapshot?> ReceiveSchematicSnapshotAsync()
    {
        if (schematicSyncRunning) return null;
        schematicSyncRunning = true;
        try
        {
            using CancellationTokenSource cancellation = new();
            SchematicConnectorServer server;
            try { server = SchematicConnectorServer.Start(cancellation.Token); }
            catch (Exception error)
            {
                await ConfirmAsync("无法打开本机连接", error.Message);
                return null;
            }
            await using (server)
            {
                Task<string> snapshotTask = server.WaitForSnapshotAsync(cancellation.Token);
                var wait = new SchematicWaitWindow(server.Port);
                Task<bool> dialogTask = wait.ShowDialog<bool>(this);
                Task completed = await Task.WhenAny(snapshotTask, dialogTask);
                if (completed == snapshotTask)
                {
                    wait.Close();
                    string json;
                    try { json = await snapshotTask; }
                    catch (Exception error)
                    {
                        await ConfirmAsync("无法读取原理图", error.Message);
                        return null;
                    }
                    try { await dialogTask; } catch { }
                    try { return SchematicSnapshotReader.Parse(json); }
                    catch (Exception error)
                    {
                        await ConfirmAsync("原理图快照无效", error.Message);
                        return null;
                    }
                }
                cancellation.Cancel();
                try { await snapshotTask; } catch (OperationCanceledException) { }
                return null;
            }
        }
        finally { schematicSyncRunning = false; }
    }

    private async Task ShowFirstImportAsync(SchematicSnapshot snapshot)
    {
        SchematicRecognitionResult recognition = SchematicRecognizer.Recognize(snapshot);
        if (recognition.Controllers.Count == 0 || recognition.SelectedController is null)
        {
            await ConfirmAsync("未识别到ESP32主控", string.Join("\n", recognition.Warnings));
            return;
        }
        var dialog = new SchematicImportWindow(snapshot, recognition);
        if (await dialog.ShowDialog<bool>(this) != true || dialog.FinalRecognition?.SelectedController is null) return;
        string sdk = SdkRunner.Discover() ?? (hasProject ? project.SdkPath : "");
        ProjectConfig imported = SchematicSyncPlanner.CreateProject(dialog.FinalRecognition, dialog.SelectedProposals, sdk);
        StartProjectConfig(imported);
        SetStatus("已从嘉立创EDA导入 · 请检查配置后保存工程");
    }
}
