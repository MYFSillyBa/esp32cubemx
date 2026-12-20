using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Local, deterministic recognition of an ESP32 schematic. Does not use AI or any network service.</summary>
public static class SchematicRecognizer
{
    private static readonly Regex UartLabel = new(@"(?:^|[^A-Z0-9])U(?:ART)?[ _-]?(\d*)[ _-]?(TXD?|RXD?)(?:$|[^A-Z0-9])", RegexOptions.Compiled);
    private static readonly Regex I2cLabel = new(@"(?:^|[^A-Z0-9])I2C[ _-]?(\d*)[ _-]?(SDA|SCL)(?:$|[^A-Z0-9])", RegexOptions.Compiled);
    private static readonly Regex I2cPlain = new(@"(?:^|[^A-Z0-9])(SDA|SCL)(?:$|[^A-Z0-9])", RegexOptions.Compiled);
    private static readonly Regex SpiLabel = new(@"(?:^|[^A-Z0-9])SPI[ _-]?(\d*)[ _-]?(SCLK|SCK|MOSI|MISO|CS|SS|NSS)(?:$|[^A-Z0-9])", RegexOptions.Compiled);
    private static readonly Regex ReferenceNumber = new(@"\d+$", RegexOptions.Compiled);

    public static SchematicRecognitionResult Recognize(SchematicSnapshot snapshot, SchematicControllerCandidate? selected = null)
    {
        IReadOnlyList<SchematicControllerCandidate> controllers = FindControllers(snapshot);
        SchematicControllerCandidate? chosen = selected ?? controllers.FirstOrDefault();
        if (chosen is null)
            return new() { Snapshot = snapshot, Controllers = controllers, Warnings = ["没有在原理图中识别到 ESP32 主控。请检查主控型号/封装字段，或从候选列表手动选择。"] };
        List<string> warnings = [];
        List<SchematicProposal> proposals = BuildProposals(snapshot, chosen, warnings);
        return new()
        {
            Snapshot = snapshot,
            Controllers = controllers,
            SelectedController = chosen,
            Proposals = proposals.OrderBy(p => p.Category == "pin" ? 0 : 1).ThenBy(p => p.Pin).ThenBy(p => p.Instance, StringComparer.Ordinal).ToArray(),
            Warnings = warnings.Distinct().ToArray()
        };
    }

    private static SchematicControllerCandidate[] FindControllers(SchematicSnapshot snapshot)
    {
        List<SchematicControllerCandidate> results = [];
        foreach (SchematicComponent component in snapshot.Components)
        {
            string[] tokens = MatchTokens(component).ToArray();
            if (tokens.Length == 0) continue;
            Dictionary<(string Target, string PackageId), (DevicePackage Package, int Score, string Token)> local = [];
            foreach (DevicePackage package in PackageCatalog.All)
            {
                string packageName = Normalize(package.Name);
                if (packageName.Length < 5) continue;
                int best = 0;
                string matchedToken = "";
                foreach (string token in tokens)
                {
                    int score = ScoreToken(token, packageName);
                    if (score > best) { best = score; matchedToken = token; }
                }
                if (best == 0) continue;
                int scoreWithPins = best + (component.Pins.Count == package.Pins.Count ? 15 : Math.Abs(component.Pins.Count - package.Pins.Count) <= 2 ? 4 : 0);
                var key = (package.Target, package.Id);
                if (!local.TryGetValue(key, out var existing) || scoreWithPins > existing.Score)
                    local[key] = (package, scoreWithPins, matchedToken);
            }
            if (local.Count == 0) continue;
            int max = local.Values.Max(item => item.Score);
            foreach (var item in local.Values.Where(item => item.Score >= Math.Max(60, max - 20)).OrderByDescending(item => item.Score).ThenBy(item => item.Package.Id, StringComparer.Ordinal).Take(8))
            {
                ChipDefinition chip = ChipCatalog.Get(item.Package.Target);
                string evidence = $"位号 {component.Reference}：器件字段“{item.Token}”匹配 {item.Package.Name}（{item.Package.PackageType}，{item.Package.Pins.Count} 引脚）";
                results.Add(new(component.Reference, item.Package.Target, item.Package.Id,
                    $"{chip.Name} · {item.Package.Name}", evidence, item.Score));
            }
        }
        return results.OrderByDescending(c => c.Score).ThenBy(c => c.Reference, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Target, StringComparer.Ordinal).ThenBy(c => c.PackageId, StringComparer.Ordinal).Take(30).ToArray();
    }

    private static IEnumerable<string> MatchTokens(SchematicComponent component)
    {
        List<string> raw = [component.Name, component.DeviceName, component.Footprint ?? "", component.Value];
        foreach (string key in new[] { "Name", "Value", "DeviceName", "FootprintName", "Manufacturer Part", "Supplier Part", "LCSC Part", "Part Number" })
            if (component.Attributes.TryGetValue(key, out string? value)) raw.Add(value);
        if (component.Footprint is not null) raw.Add(component.Footprint);
        foreach (string value in raw.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            string text = value.Trim();
            if (text.Contains('{') || text.Contains('}')) continue;
            string normalized = Normalize(text);
            if (normalized.Length >= 5) yield return normalized;
        }
    }

    private static int ScoreToken(string token, string packageName)
    {
        if (token == packageName) return 120;
        if (token.StartsWith(packageName, StringComparison.Ordinal) && token.Length - packageName.Length <= 12) return 110;
        if (token.Contains(packageName, StringComparison.Ordinal)) return 100;
        if (packageName.StartsWith(token, StringComparison.Ordinal)) return 80;
        return 0;
    }

    private static string Normalize(string text) => Regex.Replace(text.ToUpperInvariant(), "[^A-Z0-9]", "");

    private sealed record ConnectedPin(int Gpio, string Net, SchematicPin Pin, PinDefinition Definition);

    private static List<SchematicProposal> BuildProposals(SchematicSnapshot snapshot, SchematicControllerCandidate candidate, List<string> warnings)
    {
        List<SchematicProposal> proposals = [];
        SchematicComponent? controller = snapshot.Components.FirstOrDefault(c => c.Reference.Equals(candidate.Reference, StringComparison.OrdinalIgnoreCase));
        DevicePackage? package = PackageCatalog.All.FirstOrDefault(p => p.Target == candidate.Target && p.Id == candidate.PackageId);
        if (controller is null || package is null)
        {
            warnings.Add("找不到所选主控或封装资料。");
            return proposals;
        }
        ChipDefinition chip = ChipCatalog.Get(candidate.Target);
        ProjectConfig memoryContext = new() { Target = candidate.Target, PackageId = package.Id, OctalMemory = package.OctalMemoryRequired };
        Dictionary<int, PinDefinition> chipPins = chip.Pins.ToDictionary(p => p.Number);
        Dictionary<int, ConnectedPin> connected = [];
        int unmatched = 0;
        foreach (SchematicPin pin in controller.Pins)
        {
            PhysicalPin? physical = MatchPhysicalPin(package, pin);
            if (physical is null) { unmatched++; continue; }
            if (!physical.IsExposedGpio || !physical.Gpio.HasValue) continue;
            if (string.IsNullOrWhiteSpace(pin.Net)) continue;
            int gpio = physical.Gpio.Value;
            if (!chipPins.TryGetValue(gpio, out PinDefinition? definition)) continue;
            if (definition.Reserved || ConfigValidator.IsMemoryReserved(memoryContext, gpio))
            {
                warnings.Add($"已跳过 {controller.Reference} 的 GPIO{gpio}（引脚 {pin.Number}，Flash/PSRAM 保留）。");
                continue;
            }
            connected[gpio] = new(gpio, pin.Net, pin, definition);
        }
        if (unmatched > Math.Max(2, controller.Pins.Count / 3))
            warnings.Add($"{controller.Reference} 有 {unmatched} 个引脚号未能与封装 {package.Name} 对应，请核对原理图符号与封装。");
        if (connected.Count == 0)
        {
            warnings.Add("主控已识别，但没有找到已连接的 GPIO（请检查原理图网络连接）。");
            return proposals;
        }

        Dictionary<string, List<(SchematicComponent Component, SchematicPin Pin)>> pinsByNet = [];
        foreach (SchematicComponent component in snapshot.Components)
            foreach (SchematicPin pin in component.Pins)
            {
                if (string.IsNullOrWhiteSpace(pin.Net)) continue;
                if (!pinsByNet.TryGetValue(pin.Net, out var list)) pinsByNet[pin.Net] = list = [];
                list.Add((component, pin));
            }
        Dictionary<string, List<ConnectedPin>> connectedByNet = connected.Values.GroupBy(c => c.Net, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        Dictionary<int, SchematicProposal> pins = [];
        HashSet<string> usedInstances = new(StringComparer.OrdinalIgnoreCase);

        void AddPeripheral(string kind, string instance, string title, string detail, string evidence, SchematicConfidence confidence)
        {
            if (!usedInstances.Add(instance)) return;
            proposals.Add(new()
            {
                Id = $"peripheral:{instance}", Category = "peripheral", Kind = kind, Instance = instance,
                Title = title, Detail = detail, Evidence = evidence, Confidence = confidence
            });
        }

        bool AddPin(ConnectedPin cp, string function, SchematicConfidence confidence, string evidence, string detail, bool pullUp = false, bool pullDown = false)
        {
            if (!cp.Definition.Functions.Contains(function))
            {
                warnings.Add($"GPIO{cp.Gpio} 不支持 {function}，已跳过这条自动配置。");
                return false;
            }
            if (pins.TryGetValue(cp.Gpio, out SchematicProposal? existing))
            {
                if (existing.Function == function && confidence < existing.Confidence)
                {
                    existing.Confidence = confidence;
                    existing.Evidence = evidence;
                    existing.Detail = detail;
                }
                return existing.Function == function;
            }
            SchematicConfidence actual = confidence;
            if (actual == SchematicConfidence.Confirmed && (cp.Definition.Note.Contains("启动") || cp.Definition.Note.Contains("USB")))
            {
                actual = SchematicConfidence.Probable;
                warnings.Add($"GPIO{cp.Gpio} 是启动采样或 USB 复用引脚，自动建议已降为“推测”，请确认后再应用。");
            }
            string label = cp.Net.Length <= 48 ? cp.Net : cp.Net[..48];
            SchematicProposal proposal = new()
            {
                Id = $"pin:{cp.Gpio}", Category = "pin", Pin = cp.Gpio, Function = function, Title = $"GPIO{cp.Gpio} → {function}",
                Detail = detail, Evidence = evidence, Confidence = actual, PullUp = pullUp, PullDown = pullDown, Label = label, Net = cp.Net
            };
            pins[cp.Gpio] = proposal;
            proposals.Add(proposal);
            return true;
        }

        // USB-UART bridge topology has priority over guessed roles from net names.
        Dictionary<string, (ConnectedPin Pin, string Evidence)> bridgeRoles = new(StringComparer.OrdinalIgnoreCase);
        foreach (SchematicComponent component in snapshot.Components.Where(IsUartBridge))
        {
            if (component.Reference.Equals(controller.Reference, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (SchematicPin pin in component.Pins)
            {
                if (string.IsNullOrWhiteSpace(pin.Net) || !TryBridgePinRole(pin.Name, out bool bridgeTransmits)) continue;
                if (!connectedByNet.TryGetValue(pin.Net, out var targets)) continue;
                string mcuRole = bridgeTransmits ? "RX" : "TX";
                foreach (ConnectedPin target in targets)
                {
                    string evidence = $"{component.Reference}（{component.Name}）的 {pin.Name} 经网络 {pin.Net} 接到 {controller.Reference}.{target.Pin.Number}（GPIO{target.Gpio}）";
                    bridgeRoles.TryAdd(mcuRole, (target, evidence));
                }
            }
        }
        if (bridgeRoles.TryGetValue("TX", out var bridgeTx) && bridgeRoles.TryGetValue("RX", out var bridgeRx) && bridgeTx.Pin.Gpio != bridgeRx.Pin.Gpio)
        {
            TryAddUart(bridgeTx.Pin, bridgeRx.Pin, null, SchematicConfidence.Confirmed, $"{bridgeTx.Evidence}；{bridgeRx.Evidence}", warnings, pins, chip, candidate.Target, usedInstances, AddPeripheral, AddPin);
        }
        else
        {
            Dictionary<int, Dictionary<string, ConnectedPin>> uartGroups = [];
            foreach (ConnectedPin cp in connected.Values)
            {
                if (!TryParseUartLabel(cp.Net, out string role, out int? instance)) continue;
                int key = instance ?? -1;
                if (!uartGroups.TryGetValue(key, out var group)) uartGroups[key] = group = [];
                group.TryAdd(role, cp);
            }
            foreach (var group in uartGroups.OrderBy(pair => pair.Key < 0 ? 1 : 0).ThenBy(pair => pair.Key))
            {
                if (!group.Value.TryGetValue("TX", out var tx) || !group.Value.TryGetValue("RX", out var rx)) continue;
                if (rx.Gpio == tx.Gpio) continue;
                int? instance = group.Key >= 0 ? group.Key : null;
                string evidence = $"网络标签 {tx.Net} / {rx.Net} 明确表明一组 UART 信号";
                if (TryAddUart(tx, rx, instance, instance.HasValue ? SchematicConfidence.Confirmed : SchematicConfidence.Probable, evidence, warnings, pins, chip, candidate.Target, usedInstances, AddPeripheral, AddPin)) break;
            }
        }

        // I2C buses.
        Dictionary<int, Dictionary<string, ConnectedPin>> i2cGroups = [];
        foreach (ConnectedPin cp in connected.Values)
        {
            if (!TryParseI2cLabel(cp.Net, out string role, out int? instance)) continue;
            int key = instance ?? -1;
            if (!i2cGroups.TryGetValue(key, out var group)) i2cGroups[key] = group = [];
            group.TryAdd(role, cp);
        }
        foreach (var group in i2cGroups.OrderBy(pair => pair.Key < 0 ? 1 : 0).ThenBy(pair => pair.Key))
        {
            if (!group.Value.TryGetValue("SDA", out var sda) || !group.Value.TryGetValue("SCL", out var scl) || sda.Gpio == scl.Gpio) continue;
            int? instance = group.Key >= 0 ? group.Key : null;
            bool named = IsI2cNamedNet(sda.Net) && IsI2cNamedNet(scl.Net);
            string evidence = $"网络标签 {sda.Net} 与 {scl.Net} 对应 I²C 的 SDA/SCL";
            TryAddI2c(sda, scl, instance, named ? SchematicConfidence.Confirmed : SchematicConfidence.Probable, evidence, warnings, pins, chip, candidate.Target, usedInstances, AddPeripheral, AddPin);
        }

        // SPI buses.
        Dictionary<int, Dictionary<string, ConnectedPin>> spiGroups = [];
        foreach (ConnectedPin cp in connected.Values)
        {
            if (!TryParseSpiLabel(cp.Net, out string role, out int? instance)) continue;
            int key = instance ?? -1;
            if (!spiGroups.TryGetValue(key, out var group)) spiGroups[key] = group = [];
            group.TryAdd(role, cp);
        }
        foreach (var group in spiGroups.OrderBy(pair => pair.Key < 0 ? 1 : 0).ThenBy(pair => pair.Key))
        {
            if (!group.Value.TryGetValue("SCLK", out var sclk) || !group.Value.TryGetValue("MOSI", out var mosi) || sclk.Gpio == mosi.Gpio) continue;
            int? instance = group.Key >= 0 ? group.Key : null;
            group.Value.TryGetValue("MISO", out var miso);
            group.Value.TryGetValue("CS", out var cs);
            string evidence = $"网络标签 {string.Join("、", new[] { sclk.Net, mosi.Net, miso?.Net, cs?.Net }.Where(n => n is not null))} 对应一组 SPI 信号";
            bool named = new[] { sclk, mosi, miso, cs }.Where(p => p is not null).All(p => p!.Net.StartsWith("SPI", StringComparison.OrdinalIgnoreCase) || p.Net.Contains("SPI_", StringComparison.OrdinalIgnoreCase));
            TryAddSpi(sclk, mosi, miso, cs, instance, named ? SchematicConfidence.Confirmed : SchematicConfidence.Probable, evidence, warnings, pins, chip, candidate.Target, usedInstances, AddPeripheral, AddPin);
        }

        // ADC-capable pins with an explicit analog/net label.
        foreach (ConnectedPin cp in connected.Values.Where(p => !pins.ContainsKey(p.Gpio)))
        {
            if (!cp.Net.Contains("ADC", StringComparison.OrdinalIgnoreCase)) continue;
            string? adcFunction = cp.Definition.Functions.FirstOrDefault(f => f.StartsWith("ADC1_", StringComparison.Ordinal)) ?? cp.Definition.Functions.FirstOrDefault(f => f.StartsWith("ADC2_", StringComparison.Ordinal));
            if (adcFunction is null) continue;
            string instance = adcFunction.Split('_')[0];
            if (!PeripheralCatalog.IsAvailable(candidate.Target, "ADC", instance)) continue;
            AddPeripheral("ADC", instance, "ADC 模拟采样", "可采样引脚；衰减、采样率和连续模式请在软件中按实际电路调整。", $"GPIO{cp.Gpio} 具备 {adcFunction} 功能，网络 {cp.Net} 带 ADC 标识", SchematicConfidence.Probable);
            AddPin(cp, adcFunction, SchematicConfidence.Probable, $"模拟网络 {cp.Net} 接到 {controller.Reference}.{cp.Pin.Number}（GPIO{cp.Gpio}），{adcFunction} 可用", "自动建议使用该引脚的 ADC 通道，请确认测量范围与衰减。");
        }

        // Discrete circuits: button to GND/VCC and LED via a resistor.
        foreach (ConnectedPin cp in connected.Values.Where(p => !pins.ContainsKey(p.Gpio)))
        {
            if (IsGroundNet(cp.Net) || IsPowerNet(cp.Net)) continue;
            if (!pinsByNet.TryGetValue(cp.Net, out var others)) continue;
            if (TryDetectButton(cp, others, controller, pinsByNet, out bool toGround, out string buttonEvidence))
            {
                bool pull = cp.Definition.HasPull;
                if (!pull) warnings.Add($"GPIO{cp.Gpio} 没有内部上下拉，按键电路请确保外部有上拉/下拉。");
                AddPin(cp, "GPIO_Input", SchematicConfidence.Confirmed, buttonEvidence,
                    toGround ? "检测到按键/开关另一端接地，建议输入并启用内部上拉。" : "检测到按键/开关另一端接电源，建议输入并启用内部下拉。",
                    pullUp: pull && toGround, pullDown: pull && !toGround);
                continue;
            }
            if (TryDetectLed(cp, others, controller, pinsByNet, out string ledEvidence))
            {
                AddPin(cp, "GPIO_Output", SchematicConfidence.Confirmed, ledEvidence, "检测到 LED（直接或经限流电阻）接到该 GPIO；请确认驱动极性。");
                continue;
            }
            string upper = cp.Net.ToUpperInvariant();
            if (upper.Contains("LED") || upper.Contains("指示灯"))
            {
                AddPin(cp, "GPIO_Output", SchematicConfidence.Probable, $"网络名 {cp.Net} 含 LED 标识", "疑似 LED 指示电路，建议 GPIO 输出；请确认极性。");
                continue;
            }
            if (upper.Contains("KEY") || upper.Contains("BUTTON") || upper.Contains("BTN"))
            {
                bool pull = cp.Definition.HasPull;
                AddPin(cp, "GPIO_Input", SchematicConfidence.Probable, $"网络名 {cp.Net} 含按键标识", "疑似按键输入，建议启用内部上拉；请确认按键接法。", pullUp: pull);
                continue;
            }
            if (upper.Contains("RESET") || upper.Contains("EN"))
            {
                warnings.Add($"GPIO{cp.Gpio} 的网络 {cp.Net} 看起来是复位/使能信号，未自动配置为 GPIO；请确认。");
                continue;
            }
            AddPin(cp, "GPIO_Input", SchematicConfidence.Probable, $"网络 {cp.Net} 接到 {controller.Reference}.{cp.Pin.Number}（GPIO{cp.Gpio}），但暂未识别出确定的外设功能", "建议先设为 GPIO 输入，请在软件中确认实际用途。");
        }

        return proposals;
    }

    private static bool TryAddUart(ConnectedPin tx, ConnectedPin rx, int? explicitInstance, SchematicConfidence confidence, string evidence, List<string> warnings,
        Dictionary<int, SchematicProposal> pins, ChipDefinition chip, string target, HashSet<string> usedInstances,
        Action<string, string, string, string, string, SchematicConfidence> addPeripheral, Func<ConnectedPin, string, SchematicConfidence, string, string, bool, bool, bool> addPin)
    {
        if (pins.ContainsKey(tx.Gpio) || pins.ContainsKey(rx.Gpio)) return false;
        IEnumerable<string> instances = PeripheralCatalog.Names(target, "UART");
        if (explicitInstance is int number) instances = instances.Where(i => i == $"UART{number}");
        else instances = instances.OrderBy(i => i == "UART0" ? 1 : 0).ThenBy(i => i.Length).ThenBy(i => i, StringComparer.Ordinal);
        foreach (string instance in instances)
        {
            string txFunction = instance + "_TX", rxFunction = instance + "_RX";
            if (!tx.Definition.Functions.Contains(txFunction) || !rx.Definition.Functions.Contains(rxFunction)) continue;
            string bridge = evidence.Contains("CH", StringComparison.OrdinalIgnoreCase) || evidence.Contains("桥", StringComparison.Ordinal) ? "USB 转串口桥" : "网络标签";
            addPeripheral("UART", instance, $"{instance} 串口", "已自动识别 TX/RX 引脚；默认 115200 8N1，可在软件中调整。", evidence, confidence);
            addPin(tx, txFunction, confidence, evidence + $"；TX → {instance}_TX", $"网络 {tx.Net} 连接到 {tx.Pin.Number} 号引脚（GPIO{tx.Gpio}），按 {bridge} 建议作为串口发送。", false, false);
            addPin(rx, rxFunction, confidence, evidence + $"；RX → {instance}_RX", $"网络 {rx.Net} 连接到 {rx.Pin.Number} 号引脚（GPIO{rx.Gpio}），按 {bridge} 建议作为串口接收。", false, false);
            return true;
        }
        if (explicitInstance.HasValue) warnings.Add($"网络标签指定 UART{explicitInstance.Value}，但当前主控/封装在对应 GPIO 上没有这组复用功能，未自动配置。");
        return false;
    }

    private static bool TryAddI2c(ConnectedPin sda, ConnectedPin scl, int? explicitInstance, SchematicConfidence confidence, string evidence, List<string> warnings,
        Dictionary<int, SchematicProposal> pins, ChipDefinition chip, string target, HashSet<string> usedInstances,
        Action<string, string, string, string, string, SchematicConfidence> addPeripheral, Func<ConnectedPin, string, SchematicConfidence, string, string, bool, bool, bool> addPin)
    {
        if (pins.ContainsKey(sda.Gpio) || pins.ContainsKey(scl.Gpio)) return false;
        IEnumerable<string> instances = PeripheralCatalog.Names(target, "I2C");
        if (explicitInstance is int number) instances = instances.Where(i => i == $"I2C{number}");
        foreach (string instance in instances.OrderBy(i => i.Length).ThenBy(i => i, StringComparer.Ordinal))
        {
            string sdaFunction = instance + "_SDA", sclFunction = instance + "_SCL";
            if (!sda.Definition.Functions.Contains(sdaFunction) || !scl.Definition.Functions.Contains(sclFunction)) continue;
            addPeripheral("I2C", instance, $"{instance} I²C 总线", "已识别 SDA/SCL；建议在硬件上保留外部上拉，速率为默认 100 kHz。", evidence, confidence);
            addPin(sda, sdaFunction, confidence, evidence + $"；SDA → {sdaFunction}", $"网络 {sda.Net} 接到 {sda.Pin.Number} 号引脚（GPIO{sda.Gpio}）。", true, false);
            addPin(scl, sclFunction, confidence, evidence + $"；SCL → {sclFunction}", $"网络 {scl.Net} 接到 {scl.Pin.Number} 号引脚（GPIO{scl.Gpio}）。", true, false);
            return true;
        }
        return false;
    }

    private static bool TryAddSpi(ConnectedPin sclk, ConnectedPin mosi, ConnectedPin? miso, ConnectedPin? cs, int? explicitInstance, SchematicConfidence confidence, string evidence, List<string> warnings,
        Dictionary<int, SchematicProposal> pins, ChipDefinition chip, string target, HashSet<string> usedInstances,
        Action<string, string, string, string, string, SchematicConfidence> addPeripheral, Func<ConnectedPin, string, SchematicConfidence, string, string, bool, bool, bool> addPin)
    {
        if (pins.ContainsKey(sclk.Gpio) || pins.ContainsKey(mosi.Gpio) || (miso is not null && pins.ContainsKey(miso.Gpio)) || (cs is not null && pins.ContainsKey(cs.Gpio))) return false;
        IEnumerable<string> instances = PeripheralCatalog.Names(target, "SPI");
        if (explicitInstance is int number) instances = instances.Where(i => i == $"SPI{number}");
        foreach (string instance in instances.OrderBy(i => i.Length).ThenBy(i => i, StringComparer.Ordinal))
        {
            string sclkFunction = instance + "_SCLK", mosiFunction = instance + "_MOSI";
            if (!sclk.Definition.Functions.Contains(sclkFunction) || !mosi.Definition.Functions.Contains(mosiFunction)) continue;
            if (miso is not null && !miso.Definition.Functions.Contains(instance + "_MISO")) continue;
            if (cs is not null && !cs.Definition.Functions.Contains(instance + "_CS")) continue;
            addPeripheral("SPI", instance, $"{instance} SPI 总线", "已识别 SCLK/MOSI/MISO/CS 中的可用信号；时钟、模式和片选请在软件中按器件确认。", evidence, confidence);
            addPin(sclk, sclkFunction, confidence, evidence + $"；SCLK → {sclkFunction}", $"网络 {sclk.Net} 接到 GPIO{sclk.Gpio}。", false, false);
            addPin(mosi, mosiFunction, confidence, evidence + $"；MOSI → {mosiFunction}", $"网络 {mosi.Net} 接到 GPIO{mosi.Gpio}。", false, false);
            if (miso is not null && miso.Definition.Functions.Contains(instance + "_MISO"))
                addPin(miso, instance + "_MISO", confidence, evidence + $"；MISO → {instance}_MISO", $"网络 {miso.Net} 接到 GPIO{miso.Gpio}。", false, false);
            if (cs is not null && cs.Definition.Functions.Contains(instance + "_CS"))
                addPin(cs, instance + "_CS", confidence, evidence + $"；CS → {instance}_CS", $"网络 {cs.Net} 接到 GPIO{cs.Gpio}。", false, false);
            return true;
        }
        return false;
    }

    private static PhysicalPin? MatchPhysicalPin(DevicePackage package, SchematicPin pin)
    {
        if (int.TryParse(pin.Number, out int number))
        {
            PhysicalPin? byNumber = package.Pins.FirstOrDefault(p => p.Number == number);
            if (byNumber is not null) return byNumber;
        }
        string normalized = Normalize(pin.Name);
        PhysicalPin? byName = package.Pins.FirstOrDefault(p => Normalize(p.Name) == normalized && normalized.Length > 0);
        if (byName is not null) return byName;
        Match match = Regex.Match(pin.Name.Trim().ToUpperInvariant(), @"^(?:GPIO|IO)(\d+)$");
        if (match.Success && int.TryParse(match.Groups[1].Value, out int gpio))
            return package.Pins.FirstOrDefault(p => p.Gpio == gpio);
        return null;
    }

    private static bool TryParseUartLabel(string net, out string role, out int? instance)
    {
        role = ""; instance = null;
        Match match = UartLabel.Match(net.ToUpperInvariant());
        if (!match.Success) return false;
        role = match.Groups[2].Value.StartsWith("TX", StringComparison.Ordinal) ? "TX" : "RX";
        if (int.TryParse(match.Groups[1].Value, out int number)) instance = number;
        return true;
    }

    private static bool TryParseI2cLabel(string net, out string role, out int? instance)
    {
        role = ""; instance = null;
        string upper = net.ToUpperInvariant();
        Match match = I2cLabel.Match(upper);
        if (match.Success)
        {
            role = match.Groups[2].Value;
            if (int.TryParse(match.Groups[1].Value, out int number)) instance = number;
            return true;
        }
        match = I2cPlain.Match(upper);
        if (!match.Success) return false;
        role = match.Groups[1].Value;
        return true;
    }

    private static bool IsI2cNamedNet(string net) => I2cLabel.IsMatch(net.ToUpperInvariant());

    private static bool TryParseSpiLabel(string net, out string role, out int? instance)
    {
        role = ""; instance = null;
        Match match = SpiLabel.Match(net.ToUpperInvariant());
        if (!match.Success) return false;
        role = match.Groups[2].Value switch { "SCK" => "SCLK", "SS" or "NSS" => "CS", var value => value };
        if (int.TryParse(match.Groups[1].Value, out int number)) instance = number;
        return true;
    }

    private static bool TryBridgePinRole(string pinName, out bool transmits)
    {
        transmits = false;
        string normalized = Normalize(pinName);
        Match match = Regex.Match(normalized, @"^(TXD?|RXD?)\d*$");
        if (!match.Success) return false;
        transmits = match.Groups[1].Value.StartsWith("TX", StringComparison.Ordinal);
        return true;
    }

    private static bool IsUartBridge(SchematicComponent component)
    {
        string text = $"{component.Reference} {component.Name} {component.DeviceName} {string.Join(" ", component.Attributes.Values)}".ToUpperInvariant();
        return Regex.IsMatch(text, @"CH340|CH341|CH343|CH9102|CP210|FT232|FT2232|PL2303|USB[_\s-]?UART|USB" + "转串口");
    }

    private static bool IsSwitch(SchematicComponent component)
    {
        if (Regex.IsMatch(component.Reference, @"^(SW|KEY|K|BTN)\d+$", RegexOptions.IgnoreCase)) return true;
        string text = $"{component.Name} {component.DeviceName} {string.Join(" ", component.Attributes.Values)}".ToUpperInvariant();
        return text.Contains("SWITCH") || text.Contains("BUTTON") || text.Contains("KEY") || text.Contains("轻触") || text.Contains("按键") || text.Contains("开关");
    }

    private static bool IsLed(SchematicComponent component)
    {
        if (Regex.IsMatch(component.Reference, @"^LED\d+$", RegexOptions.IgnoreCase)) return true;
        string text = $"{component.Name} {component.DeviceName} {string.Join(" ", component.Attributes.Values)}".ToUpperInvariant();
        return text.Contains("LED") || text.Contains("发光");
    }

    private static bool IsResistor(SchematicComponent component)
    {
        if (Regex.IsMatch(component.Reference, @"^R\d+$", RegexOptions.IgnoreCase)) return true;
        string text = $"{component.Name} {component.DeviceName} {string.Join(" ", component.Attributes.Values)}".ToUpperInvariant();
        return text.Contains("RES") || text.Contains("电阻");
    }

    private static bool IsGroundNet(string net)
    {
        string normalized = net.ToUpperInvariant();
        return normalized == "GND" || normalized == "AGND" || normalized == "PGND" || normalized == "DGND" || normalized == "VSS"
            || normalized.EndsWith("GND", StringComparison.Ordinal) || normalized.StartsWith("GND_", StringComparison.Ordinal) || normalized.Contains("GROUND");
    }

    private static bool IsPowerNet(string net)
    {
        string normalized = net.ToUpperInvariant();
        return Regex.IsMatch(normalized, @"(^|_)(3V3|3\.3V|VCC|VDD|5V|VBUS|VBAT|VIN|PWR)([0-9_]*|$)");
    }

    private static bool TryDetectButton(ConnectedPin cp, List<(SchematicComponent Component, SchematicPin Pin)> others, SchematicComponent controller,
        Dictionary<string, List<(SchematicComponent Component, SchematicPin Pin)>> pinsByNet, out bool toGround, out string evidence)
    {
        toGround = false; evidence = "";
        foreach (var (component, pin) in others)
        {
            if (component.Reference.Equals(controller.Reference, StringComparison.OrdinalIgnoreCase) || !IsSwitch(component)) continue;
            foreach (SchematicPin other in component.Pins)
            {
                if (string.Equals(other.Number, pin.Number, StringComparison.OrdinalIgnoreCase)) continue;
                string? otherNet = other.Net;
                if (string.IsNullOrWhiteSpace(otherNet) || otherNet == cp.Net) continue;
                if (IsGroundNet(otherNet)) { toGround = true; evidence = $"网络 {cp.Net} 接 {component.Reference}（{component.Name}）的 {pin.Name}，另一端经网络 {otherNet} 接地"; return true; }
                if (IsPowerNet(otherNet)) { toGround = false; evidence = $"网络 {cp.Net} 接 {component.Reference}（{component.Name}）的 {pin.Name}，另一端经网络 {otherNet} 接电源"; return true; }
            }
        }
        return false;
    }

    private static bool TryDetectLed(ConnectedPin cp, List<(SchematicComponent Component, SchematicPin Pin)> others, SchematicComponent controller,
        Dictionary<string, List<(SchematicComponent Component, SchematicPin Pin)>> pinsByNet, out string evidence)
    {
        evidence = "";
        foreach (var (component, pin) in others)
        {
            if (component.Reference.Equals(controller.Reference, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsLed(component) && FindSupplyPin(component, pin, pinsByNet, out string directSupplyNet))
            {
                evidence = $"网络 {cp.Net} 接 {component.Reference}（{component.Name}）的 {pin.Name}，LED 另一端经网络 {directSupplyNet} 到 GND/电源";
                return true;
            }
            if (!IsResistor(component)) continue;
            foreach (SchematicPin resistorOther in component.Pins)
            {
                if (string.Equals(resistorOther.Number, pin.Number, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(resistorOther.Net) || resistorOther.Net == cp.Net) continue;
                if (!pinsByNet.TryGetValue(resistorOther.Net, out var ledNetPins)) continue;
                foreach (var (led, ledPin) in ledNetPins)
                {
                    if (led.Reference.Equals(component.Reference, StringComparison.OrdinalIgnoreCase) || !IsLed(led)) continue;
                    if (!FindSupplyPin(led, ledPin, pinsByNet, out string ledSupplyNet)) continue;
                    evidence = $"网络 {cp.Net} 经 {component.Reference}（{component.Name}）的 {pin.Name} → {resistorOther.Name}、网络 {resistorOther.Net} → {led.Reference}（{led.Name}）的 {ledPin.Name}，LED 另一端经网络 {ledSupplyNet} 到 GND/电源";
                    return true;
                }
            }
        }
        return false;
    }

    private static bool FindSupplyPin(SchematicComponent led, SchematicPin inputPin, Dictionary<string, List<(SchematicComponent Component, SchematicPin Pin)>> pinsByNet, out string supplyNet)
    {
        supplyNet = "";
        if (led.Pins.Count < 2) return false;
        foreach (SchematicPin other in led.Pins.Where(p => !string.Equals(p.Number, inputPin.Number, StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(other.Net) || other.Net == inputPin.Net) continue;
            if (!IsGroundNet(other.Net) && !IsPowerNet(other.Net)) continue;
            supplyNet = other.Net;
            return true;
        }
        return false;
    }
}
