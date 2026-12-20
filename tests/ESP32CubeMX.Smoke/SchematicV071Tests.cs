using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ESP32CubeMX.Core;

internal static class SchematicV071Tests
{
    public static async Task<int> RunAsync(string sdkPath)
    {
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new Exception("FAIL: "+label);
            Console.WriteLine("PASS: "+label);
            checks++;
        }
        SchematicProposal? Pin(SchematicRecognitionResult r,int gpio)=>r.Proposals.FirstOrDefault(p=>p.IsPin&&p.Pin==gpio);
        string PinJson(string number,string name,string net)=>$$"""{"number":"{{number}}","name":"{{name}}","net":"{{net}}"}""";
        string Snapshot(string pins,params string[] extra)=>$$"""
            {
              "schema":"esp32cubemx.jlceda-snapshot/1",
              "source":{"application":"JLCEDA Pro","clientVersion":"4.1.128","projectId":"v071-test","projectName":"v071","capturedAt":"2026-12-20T12:00:00Z"},
              "components":[
                {"reference":"U1","name":"ESP32-S3-WROOM-1","footprint":"ESP32-S3-WROOM-1","attributes":{"DeviceName":"ESP32-S3-WROOM-1","Value":"ESP32-S3-WROOM-1"},"pins":[{{pins}}]}
                {{(extra.Length>0?","+string.Join(",",extra):"")}}
              ]
            }
            """;

        // Real USB labels and connector pin names are both evidence; no fixed connector-only shortcut.
        string usbConnector="""{"reference":"USB1","name":"TYPE-C","footprint":"USB-C","attributes":{"DeviceName":"USB Type-C connector"},"pins":[{"number":"1","name":"D_P","net":"USB_C_POS"},{"number":"2","name":"D_N","net":"USB_C_NEG"}]}""";
        var usbSnapshot=SchematicSnapshotReader.Parse(Snapshot(PinJson("13","GPIO19","USB_C_NEG")+","+PinJson("14","GPIO20","USB_C_POS"),usbConnector));
        var usb=SampleRecognizer.Recognize(usbSnapshot);
        Check(Pin(usb,20) is {Function:"USB_DP",Confidence:SchematicConfidence.Confirmed} && Pin(usb,19) is {Function:"USB_DM",Confidence:SchematicConfidence.Confirmed}
            && usb.Proposals.Any(p=>p.IsPeripheral&&p.Instance.StartsWith("USBSerialJTAG",StringComparison.Ordinal)),
            "USB connector D_P/D_N topology finds both ESP32-S3 USB pads and the USB controller");
        Check(Pin(usb,20)!.Evidence.Contains("USB1.D_P")&&Pin(usb,20)!.Evidence.Contains("USB1.D_N"),"USB recognition cites the connector pin paths");

        foreach(var (plus,minus) in new[]{("USB_D_P","USB_D_N"),("UD+","UD-"),("USB_DP_MCU","USB_DN_MCU"),("USB2.0_DP","USB2.0_DM")})
        {
            var aliases=SchematicSnapshotReader.Parse(Snapshot(PinJson("13","GPIO19",minus)+","+PinJson("14","GPIO20",plus)));
            var rec=SampleRecognizer.Recognize(aliases);
            Check(Pin(rec,20)?.Function=="USB_DP"&&Pin(rec,19)?.Function=="USB_DM","USB differential alias pair is recognized: "+plus+" / "+minus);
        }
        var inverted=SchematicSnapshotReader.Parse(Snapshot(PinJson("13","GPIO19","USB_D_P")+","+PinJson("14","GPIO20","USB_D_N")));
        Check(Pin(SampleRecognizer.Recognize(inverted),20)?.Function!="USB_DP"&&Pin(SampleRecognizer.Recognize(inverted),19)?.Function!="USB_DM",
            "opposite-polarity USB labels are not silently matched to the fixed pads");

        string transceiver="""{"reference":"U5","name":"MAX3485","footprint":"SOIC-8","attributes":{"DeviceName":"MAX3485"},"pins":[{"number":"1","name":"RO","net":"RS485_RO"},{"number":"2","name":"RE","net":"GND"},{"number":"3","name":"DE","net":"RS485_DE"},{"number":"4","name":"DI","net":"RS485_DI"}]}""";
        var rsSnapshot=SchematicSnapshotReader.Parse(Snapshot(PinJson("4","GPIO4","RS485_DI")+","+PinJson("5","GPIO5","RS485_RO")+","+PinJson("6","GPIO6","RS485_DE"),transceiver));
        var rs=SampleRecognizer.Recognize(rsSnapshot);
        Check(Pin(rs,4) is {Function:"UART1_TX",Confidence:SchematicConfidence.Confirmed} && Pin(rs,5) is {Function:"UART1_RX",Confidence:SchematicConfidence.Confirmed}
            && rs.Proposals.Any(p=>p.IsPeripheral&&p.Instance=="UART1"),
            "RS-485 transceiver DI/RO topology recognizes crossed UART directions");
        Check(Pin(rs,6) is {Function:"UART1_RTS"} && Pin(rs,6)!.Evidence.Contains("DE")
            && rs.Proposals.Any(p=>p.IsPeripheral&&p.Instance=="UART1"&&p.Parameters.GetValueOrDefault("Rs485")=="1"),
            "RS-485 direction control with grounded receiver enable uses the UART RTS pin and sets the half-duplex option");

        string thermistor="""{"reference":"R_NTC1","name":"NTC Thermistor","footprint":"R0603","attributes":{"DeviceName":"NTC Thermistor","Value":"10k"},"pins":[{"number":"1","name":"1","net":"NTC_TEMP"},{"number":"2","name":"2","net":"GND"}]}""";
        string divider="""{"reference":"R1","name":"Resistor","footprint":"R0603","attributes":{"DeviceName":"Res_0603","Value":"10k"},"pins":[{"number":"1","name":"1","net":"NTC_TEMP"},{"number":"2","name":"2","net":"+3V3"}]}""";
        string sensor="""{"reference":"U6","name":"SENSOR_IC","footprint":"QFN-16","attributes":{"DeviceName":"SENSOR_IC"},"pins":[{"number":"1","name":"RST","net":"SENSOR_RST"}]}""";
        var controlSnapshot=SchematicSnapshotReader.Parse(Snapshot(PinJson("4","GPIO4","NTC_TEMP")+","+PinJson("15","GPIO3","SENSOR_RST"),thermistor,divider,sensor));
        var control=SampleRecognizer.Recognize(controlSnapshot);
        Check(Pin(control,4) is {Function:"ADC1_CH3"} && control.Proposals.Any(p=>p.IsPeripheral&&p.Instance=="ADC1"),
            "thermistor divider on an ADC-capable GPIO creates a real ADC channel and peripheral");
        Check(Pin(control,3) is {Function:"GPIO_Output"} && Pin(control,3)!.Evidence.Contains("U6"),
            "device reset/enable pin creates a reviewable GPIO output with device evidence");

        var baseSnapshot=Snapshot(PinJson("15","GPIO3","SPARE_IO"));
        var baseRecognition=SampleRecognizer.Recognize(SchematicSnapshotReader.Parse(baseSnapshot));
        Check(Pin(baseRecognition,3) is {Confidence:SchematicConfidence.Unidentified},"AI test fixture starts with an unidentified connected GPIO");
        var settings=new AiConnectionSettings("https://example.invalid/v1","test-model","test");
        string valid="""{"pins":[{"gpio":3,"function":"GPIO_Input","evidence":"SPARE_IO U1"}],"peripherals":[]}""";
        var acceptedHandler=new ScriptedAiProvider(valid);
        var ai=await SchematicAiAssistant.AnalyzeAsync(baseRecognition,settings,sdkPath,handler:acceptedHandler);
        Check(ai.Accepted==1&&ai.Rejected==0&&ai.Rejections.Count==0
            && Pin(ai.Recognition,3) is {Function:"GPIO_Input",Origin:"AI 辅助",Confidence:SchematicConfidence.Probable}
            && acceptedHandler.Calls==1,"AI suggestion for an unidentified connected pin is accepted with a structured reason list");
        var repeatHandler=new ScriptedAiProvider(valid);
        var repeat=await SchematicAiAssistant.AnalyzeAsync(ai.Recognition,settings,sdkPath,handler:repeatHandler);
        Check(repeat.Accepted==0&&repeat.Rejected==0&&repeat.Unchanged==1&&Pin(repeat.Recognition,3)?.Function=="GPIO_Input",
            "AI counts already-present identical suggestions as unchanged instead of re-adding them");

        var invalidArgs="""{"pins":[{"gpio":3,"function":"GPIO_Input","evidence":"invented evidence"}],"peripherals":[]}""";
        var badHandler=new ScriptedAiProvider(invalidArgs);
        var bad=await SchematicAiAssistant.AnalyzeAsync(baseRecognition,settings,sdkPath,handler:badHandler);
        Check(bad.Accepted==0&&bad.Rejected>=1&&bad.Rejections.Any(r=>r.Item=="GPIO3"&&r.Reason.Contains("证据"))
            && Pin(bad.Recognition,3)?.Origin!="AI 辅助","AI refusal includes an item and reason and leaves the pin unchanged");

        var retryHandler=new ScriptedAiProvider(invalidArgs,valid);
        var retry=await SchematicAiAssistant.AnalyzeAsync(baseRecognition,settings,sdkPath,handler:retryHandler);
        Check(retryHandler.Calls==2&&retry.Accepted==1&&retry.Rejected==1&&retry.Rejections.Any(r=>r.Item=="GPIO3")&&Pin(retry.Recognition,3)?.Origin=="AI 辅助",
            "AI retries once after an all-invalid first answer and reports the rejected first-round reason");

        var pairSnapshot=SchematicSnapshotReader.Parse(Snapshot(PinJson("13","GPIO19","LED1")+","+PinJson("14","GPIO20","SPARE_IO")));
        var pairRecognition=SampleRecognizer.Recognize(pairSnapshot);
        string unpaired="""{"pins":[{"gpio":20,"function":"USB_DP","evidence":"SPARE_IO U1"},{"gpio":19,"function":"USB_DM","evidence":"LED1 U1"}],"peripherals":[]}""";
        var pairHandler=new ScriptedAiProvider(unpaired);
        var pairResult=await SchematicAiAssistant.AnalyzeAsync(pairRecognition,settings,sdkPath,handler:pairHandler);
        Check(pairResult.Accepted==0&&pairResult.Rejections.Any(r=>r.Item=="GPIO20"&&r.Reason.Contains("成对"))&&pairResult.Rejections.Any(r=>r.Item=="GPIO19"&&r.Reason.Contains("成对")),
            "AI USB suggestions are refused unless both dedicated differential pins have real wiring evidence");
        return checks;
    }

    private static class SampleRecognizer
    {
        public static SchematicRecognitionResult Recognize(SchematicSnapshot snapshot)=>SchematicRecognizer.Recognize(snapshot);
    }

    private sealed class ScriptedAiProvider : HttpMessageHandler
    {
        private readonly Queue<string> answers;
        private string last="""{"pins":[],"peripherals":[]}""";
        public int Calls {get;private set;}
        public ScriptedAiProvider(params string[] answers)=>this.answers=new(answers);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            if(answers.Count>0)last=answers.Dequeue();
            string payload=JsonSerializer.Serialize(new{choices=new[]{new{message=new{content="",tool_calls=new[]{new{id="schematic",type="function",function=new{name="submit_schematic_analysis",arguments=last}}}}}},usage=new{prompt_tokens=100,completion_tokens=40}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(payload,Encoding.UTF8,"application/json")});
        }
    }
}
