using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using ESP32CubeMX.Core;

internal static class SchematicSyncTests
{
    private const string Fixture = """
    {
      "schema": "esp32cubemx.jlceda-snapshot/1",
      "source": {
        "application": "JLCEDA Pro",
        "clientVersion": "4.1.128",
        "projectId": "smoke-project",
        "projectName": "Schematic Test",
        "capturedAt": "2026-12-20T12:00:00Z"
      },
      "components": [
        {
          "reference": "U1", "name": "ESP32-S3-WROOM-1", "footprint": "ESP32-S3-WROOM-1",
          "attributes": { "DeviceName": "ESP32-S3-WROOM-1", "Value": "ESP32-S3-WROOM-1" },
          "pins": [
            { "number": "4", "name": "GPIO4", "net": "SERIAL_A" },
            { "number": "5", "name": "GPIO5", "net": "SERIAL_B" },
            { "number": "6", "name": "GPIO6", "net": "I2C0_SDA" },
            { "number": "7", "name": "GPIO7", "net": "I2C0_SCL" },
            { "number": "8", "name": "GPIO15", "net": "SPI2_SCLK" },
            { "number": "9", "name": "GPIO16", "net": "SPI2_MOSI" },
            { "number": "10", "name": "GPIO17", "net": "SPI2_MISO" },
            { "number": "11", "name": "GPIO18", "net": "SPI2_CS" },
            { "number": "12", "name": "GPIO8", "net": "KEY1" },
            { "number": "13", "name": "GPIO19", "net": "LED1" },
            { "number": "15", "name": "GPIO3", "net": "SPARE_IO" },
            { "number": "17", "name": "GPIO9", "net": "ADC_TEMP" }
          ]
        },
        {
          "reference": "U2", "name": "CH340C", "footprint": "SOP-16",
          "attributes": { "DeviceName": "CH340C" },
          "pins": [
            { "number": "2", "name": "TXD", "net": "SERIAL_A" },
            { "number": "3", "name": "RXD", "net": "SERIAL_B" }
          ]
        },
        {
          "reference": "U3", "name": "MPU6050", "footprint": "QFN-24",
          "attributes": { "DeviceName": "MPU6050" },
          "pins": [
            { "number": "24", "name": "SDA", "net": "I2C0_SDA" },
            { "number": "23", "name": "SCL", "net": "I2C0_SCL" }
          ]
        },
        {
          "reference": "SW1", "name": "SWITCH", "footprint": "SW-SMD",
          "attributes": { "DeviceName": "SWITCH" },
          "pins": [
            { "number": "1", "name": "1", "net": "KEY1" },
            { "number": "2", "name": "2", "net": "GND" }
          ]
        },
        {
          "reference": "R1", "name": "Res_0603", "footprint": "R0603",
          "attributes": { "DeviceName": "Res_0603", "Value": "1k" },
          "pins": [
            { "number": "1", "name": "1", "net": "LED1" },
            { "number": "2", "name": "2", "net": "LED_A" }
          ]
        },
        {
          "reference": "LED1", "name": "LED_0603", "footprint": "LED0603",
          "attributes": { "DeviceName": "LED_0603" },
          "pins": [
            { "number": "1", "name": "A", "net": "LED_A" },
            { "number": "2", "name": "K", "net": "GND" }
          ]
        }
      ]
    }
    """;

    public static async Task<int> RunAsync(string output, string sdkPath)
    {
        int checks = 0;
        void Check(bool value, string label)
        {
            if (!value) throw new Exception("FAIL: " + label);
            Console.WriteLine("PASS: " + label);
            checks++;
        }
        SchematicProposal? Pin(IReadOnlyList<SchematicProposal> proposals, int gpio) => proposals.FirstOrDefault(p => p.Category == "pin" && p.Pin == gpio);

        var snapshot = SchematicSnapshotReader.Parse(Fixture);
        Check(snapshot.Components.Count == 6 && snapshot.Components.Single(c => c.Reference == "U1").Pins.Count == 12, "schematic snapshot parses component and pin data");
        Check(snapshot.Hash.Length == 64 && SchematicSnapshotReader.Parse(Fixture).Hash == snapshot.Hash, "schematic snapshot content hash is stable");
        Check(SchematicSnapshotReader.Parse(Fixture.Replace("2026-12-20T12:00:00Z", "2026-12-21T10:00:00Z")).Hash == snapshot.Hash, "schematic hash ignores capture timestamp");
        Check(SchematicSnapshotReader.Parse(Fixture.Replace("LED_A", "LED_B")).Hash != snapshot.Hash, "schematic hash changes with wiring");
        try { SchematicSnapshotReader.Parse(Fixture.Replace("jlceda-snapshot/1", "jlceda-snapshot/99")); Check(false, "unknown schematic snapshot schema rejected"); }
        catch (InvalidDataException) { Check(true, "unknown schematic snapshot schema rejected"); }

        var recognition = SchematicRecognizer.Recognize(snapshot);
        Check(recognition.SelectedController is { Reference: "U1", Target: "esp32s3", PackageId: "esp32s3-wroom1" }, "ESP32-S3-WROOM-1 controller and package matched");
        Check(Pin(recognition.Proposals, 4) is { Function: "UART1_RX", Confidence: SchematicConfidence.Confirmed }
            && Pin(recognition.Proposals, 5) is { Function: "UART1_TX", Confidence: SchematicConfidence.Confirmed }
            && recognition.Proposals.Any(p => p.Category == "peripheral" && p.Instance == "UART1" && p.Confidence == SchematicConfidence.Confirmed),
            "CH340 bridge topology maps crossed UART TX/RX pins and creates UART1");
        Check(Pin(recognition.Proposals, 4)!.Evidence.Contains("U2") && Pin(recognition.Proposals, 4)!.Evidence.Contains("TXD"), "UART recognition carries bridge evidence");
        Check(Pin(recognition.Proposals, 6) is { Function: "I2C0_SDA", PullUp: true } && Pin(recognition.Proposals, 7) is { Function: "I2C0_SCL", PullUp: true }, "I2C SDA/SCL labels map to GPIO and enable pull-up suggestions");
        Check(Pin(recognition.Proposals, 15) is { Function: "SPI2_SCLK" } && Pin(recognition.Proposals, 16) is { Function: "SPI2_MOSI" }
            && Pin(recognition.Proposals, 17) is { Function: "SPI2_MISO" } && Pin(recognition.Proposals, 18) is { Function: "SPI2_CS" }, "SPI labels map to a complete SPI2 bus");
        Check(Pin(recognition.Proposals, 8) is { Function: "GPIO_Input", PullUp: true, Confidence: SchematicConfidence.Confirmed } && Pin(recognition.Proposals, 8)!.Evidence.Contains("SW1"), "switch-to-ground topology maps a pulled-up input");
        Check(Pin(recognition.Proposals, 19) is { Function: "GPIO_Output", Confidence: SchematicConfidence.Probable } && Pin(recognition.Proposals, 19)!.Evidence.Contains("LED1")
            && recognition.Warnings.Any(w => w.Contains("GPIO19") && w.Contains("降为")), "LED through resistor maps to GPIO output and USB-mux pin is downgraded to a review item");
        Check(Pin(recognition.Proposals, 3) is { Function: "", Confidence: SchematicConfidence.Unidentified }, "unknown connected pin remains unconfigured");
        Check(Pin(recognition.Proposals, 9) is { Function: "ADC1_CH8" } && recognition.Proposals.Any(p => p.Instance == "ADC1"), "ADC label chooses a real analog channel");
        var ai=await SchematicAiAssistant.AnalyzeAsync(recognition,new("https://example.invalid/v1","test-model","test"),sdkPath,handler:new SchematicAiProvider());
        Check(ai.Accepted==1&&ai.Rejected==1&&Pin(ai.Recognition.Proposals,3) is {Function:"GPIO_Input",Confidence:SchematicConfidence.Probable,Origin:"AI 辅助"}&&Pin(ai.Recognition.Proposals,4)?.Function=="UART1_RX","AI schematic suggestions use validated physical pins without overriding confirmed local rules");

        var confirmed = recognition.Proposals.Where(p => SchematicSyncPlanner.DefaultProposalIds(recognition).Contains(p.Id)).ToArray();
        var project = SchematicSyncPlanner.CreateProject(recognition, confirmed, sdkPath);
        Check(project.Target == "esp32s3" && project.PackageId == "esp32s3-wroom1" && project.Name == "Schematic_Test", "first import creates the selected target, package and safe project name");
        Check(project.Pins.Any(p => p.Pin == 4 && p.Function == "UART1_RX") && project.Pins.Any(p => p.Pin == 8 && p.Function == "GPIO_Input" && p.PullUp), "first import writes confirmed pin assignments");
        Check(!project.Pins.Any(p => p.Pin == 3) && project.Peripherals.Any(p => p.Instance == "UART1"), "first import applies only confirmed proposals by default");
        Check(project.SchematicSync is { ControllerRef: "U1", Target: "esp32s3", PackageId: "esp32s3-wroom1" } state && state.Baseline.Count == confirmed.Length, "first import stores source state and baseline");
        Check(ConfigValidator.Validate(project).All(d => d.Severity != "错误"), "imported project passes existing configuration validation");
        string savedPath = Path.Combine(output, "schematic-sync-project.espmx");
        ProjectStore.Save(project, savedPath);
        var loaded = ProjectStore.Load(savedPath);
        Check(loaded.SchematicSync?.Baseline.Count == confirmed.Length && loaded.Pins.Any(p => p.Function == "UART1_TX"), "project save/load preserves schematic sync baseline and pins");

        // A net rename with the same electrical meaning is a field update, not a new pin.
        var renamedSnapshot = SchematicSnapshotReader.Parse(Fixture.Replace("KEY1", "KEY_BTN"));
        var renamedRecognition = SchematicRecognizer.Recognize(renamedSnapshot);
        var renamedPlan = SchematicSyncPlanner.PlanUpdate(project, renamedRecognition);
        var renamedChanges = renamedPlan.Changes;
        Check(renamedChanges.SingleOrDefault(c => c.Id == "pin:8") is { Action: "Update", DefaultSelected: true }
            && renamedChanges.Where(c => c.Id != "pin:8").All(c => c.Action == "Add" && !c.DefaultSelected),
            "update plan reports the changed pin and keeps never-applied probable suggestions optional");
        var renamed = SchematicSyncPlanner.ApplyUpdate(project, renamedPlan, renamedPlan.Changes.Where(c => c.DefaultSelected).Select(c => c.Id));
        Check(renamed.Pins.Single(p => p.Pin == 8).Label == "KEY_BTN" && project.Pins.Single(p => p.Pin == 8).Label == "KEY1", "apply update changes the project without mutating the input snapshot");
        Check(renamed.SchematicSync?.SnapshotHash == renamedSnapshot.Hash && SchematicSyncPlanner.PlanUpdate(renamed, renamedRecognition).Changes.All(c => c.Id != "pin:8"), "applied update refreshes baseline and does not repeat the accepted change");

        // Manual edits and locks become conflicts, not silent overwrites.
        string renamedJson = Fixture.Replace("KEY1", "KEY_BTN");
        var manual = ProjectStore.Load(savedPath);
        manual.Pins.Single(p => p.Pin == 8).Function = "GPIO_Output";
        var conflictPlan = SchematicSyncPlanner.PlanUpdate(manual, renamedRecognition);
        var conflict = conflictPlan.Changes.SingleOrDefault(c => c.Id == "pin:8");
        Check(conflict is { IsConflict: true, DefaultSelected: false, Action: "Conflict" } && conflict.Reason.Contains("手动修改"), "manual edit becomes a non-defaulted conflict");
        Check(SchematicSyncPlanner.ApplyUpdate(manual, conflictPlan, []).Pins.Single(p => p.Pin == 8).Function == "GPIO_Output", "declining a conflict keeps the manual value");
        var locked = ProjectStore.Load(savedPath);
        locked.Pins.Single(p => p.Pin == 8).Locked = true;
        var lockedPlan = SchematicSyncPlanner.PlanUpdate(locked, renamedRecognition);
        Check(lockedPlan.Changes.SingleOrDefault(c => c.Id == "pin:8") is { IsConflict: true, DefaultSelected: false }, "locked pin is never overwritten by an automatic update");

        // A topology change must keep the UART group coherent until the user confirms removal.
        var noUartSnapshot = SchematicSnapshotReader.Parse(Fixture.Replace("\"name\": \"GPIO4\", \"net\": \"SERIAL_A\"", "\"name\": \"GPIO4\", \"net\": \"SPARE_X\""));
        var noUartRecognition = SchematicRecognizer.Recognize(noUartSnapshot);
        var removalPlan = SchematicSyncPlanner.PlanUpdate(project, noUartRecognition);
        Check(removalPlan.Changes.Any(c => c.Id == "peripheral:UART1" && c.IsRemoval && !c.DefaultSelected), "uncertain topology change requires review of the UART group");
        Check(removalPlan.Changes.Count(c => c.Id is "pin:4" or "pin:5" && c.IsRemoval && !c.DefaultSelected) == 2, "wiring change marks old UART connections for review");
        var updated = SchematicSyncPlanner.ApplyUpdate(project, removalPlan, removalPlan.Changes.Where(c => c.DefaultSelected).Select(c => c.Id));
        Check(updated.Peripherals.Any(p => p.Instance == "UART1") && updated.Pins.Single(p => p.Pin == 4).Function == "UART1_RX", "default selection retains uncertain UART group");
        var removed=SchematicSyncPlanner.ApplyUpdate(project,removalPlan,["peripheral:UART1"]);
        Check(!ConfigValidator.EffectivePeripherals(removed).Any(p=>p.Instance=="UART1"),"confirmed group removal also removes associated pins");
        var deleted = ProjectStore.Load(savedPath);
        deleted.Pins.RemoveAll(p => p.Pin == 4);
        var deletedPlan = SchematicSyncPlanner.PlanUpdate(deleted, noUartRecognition);
        Check(deletedPlan.Changes.Any(c => c.Id == "pin:4" && c.IsConflict && c.Current is null), "deleted imported pin becomes a conflict instead of being silently re-added");
        var afterUnrelatedChange = SchematicSyncPlanner.ApplyUpdate(deleted, deletedPlan, []);
        Check(SchematicSyncPlanner.PlanUpdate(afterUnrelatedChange, noUartRecognition).Changes.Any(c => c.Id == "pin:4" && c.IsConflict),
            "declined conflict baseline survives an unrelated accepted change");

        // Loopback endpoint is explicit and only lives with the server instance.
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
        await using var server = SchematicConnectorServer.Start();
        string ping = await http.GetStringAsync($"http://127.0.0.1:{server.Port}/esp32cubemx/ping");
        Check(ping.Contains("esp32cubemx-connector") && server.Port is >= 41720 and <= 41729, "loopback connector server exposes a narrow local ping endpoint");
        string poll = await http.GetStringAsync($"http://127.0.0.1:{server.Port}/esp32cubemx/poll");
        Check(poll.Contains("\"command\":\"read\""), "connector poll endpoint asks the plugin for a snapshot");
        using var rejected = await http.PostAsync($"http://127.0.0.1:{server.Port}/esp32cubemx/snapshot?requestId=wrong", new StringContent(Fixture));
        Check(rejected.StatusCode==HttpStatusCode.Forbidden,"connector rejects stale request identifiers");
        using var post = await http.PostAsync($"http://127.0.0.1:{server.Port}/esp32cubemx/snapshot?requestId={server.RequestId}", new StringContent(Fixture));
        Check(post.IsSuccessStatusCode && await server.WaitForSnapshotAsync() == Fixture, "connector server completes the imported snapshot");
        using var second = await http.PostAsync($"http://127.0.0.1:{server.Port}/esp32cubemx/snapshot?requestId={server.RequestId}", new StringContent(Fixture));
        Check(second.StatusCode == HttpStatusCode.Conflict, "connector server accepts only one snapshot per user click");

        await using var chunkedServer = SchematicConnectorServer.Start();
        using TcpClient tcp = new();
        await tcp.ConnectAsync(IPAddress.Loopback, chunkedServer.Port);
        string chunkedPayload = "{\"source\":\"easyeda-chunked-request\"}";
        string chunkedRequest = $"POST /esp32cubemx/snapshot?requestId={chunkedServer.RequestId} HTTP/1.1\r\nHost: 127.0.0.1\r\nTransfer-Encoding: chunked\r\nContent-Type: text/plain\r\n\r\n{Convert.ToString(Encoding.UTF8.GetByteCount(chunkedPayload), 16)}\r\n{chunkedPayload}\r\n0\r\n\r\n";
        using NetworkStream tcpStream = tcp.GetStream();
        await tcpStream.WriteAsync(Encoding.ASCII.GetBytes(chunkedRequest));
        using StreamReader responseReader = new(tcpStream);
        string rawResponse = await responseReader.ReadToEndAsync();
        Check(rawResponse.Contains("200 OK") && await chunkedServer.WaitForSnapshotAsync() == chunkedPayload, "connector server decodes chunked POST from EasyEDA request API");

        return checks;
    }

    private sealed class SchematicAiProvider:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            string arguments="""{"pins":[{"gpio":3,"function":"GPIO_Input","evidence":"SPARE_IO U1"},{"gpio":4,"function":"GPIO_Output","evidence":"SERIAL_A U2"}],"peripherals":[]}""";
            string payload=System.Text.Json.JsonSerializer.Serialize(new{choices=new[]{new{message=new{content="",tool_calls=new[]{new{id="schematic",type="function",function=new{name="submit_schematic_analysis",arguments}}}}}},usage=new{prompt_tokens=100,completion_tokens=40}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(payload,Encoding.UTF8,"application/json")});
        }
    }
}
