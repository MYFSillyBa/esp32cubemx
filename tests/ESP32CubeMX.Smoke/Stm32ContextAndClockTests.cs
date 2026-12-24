using ESP32CubeMX.Core;

internal static class Stm32ContextAndClockTests
{
    public static async Task<int> RunAsync(string output, bool runOfficial)
    {
        int passed = 0;
        void Check(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException("FAIL: " + what);
            Console.WriteLine("PASS: " + what); passed++;
        }
        // Synthetic, minimal projection of ST's LPBAM_LPTIM_PWMGen.ioc: both configurations
        // can advertise LPBAM and TrustZoneDisabled; the named scope, not either flag, distinguishes them.
        const string reference="STM32U575ZITxQ";
        string multi=string.Join('\n', new[]{ "Mcu.UserName="+reference, "MultiConf.NbConfig=2", "MultiConf.Active=",
            @"ProjectManager.LPBAM.generateCode=PWMGen\:true;S1.Q1>PWMUpdate\=true;",
            "CONF1.ConfName=", "CONF1.Mcu.UserName="+reference, "CONF1.Mcu.ContextProject=TrustZoneDisabled",
            "CONF1.Mcu.IP2=LPBAM", "CONF1.RCC.HCLKFreq_Value=160000000",
            "CONF2.ConfName=PWMGen", "CONF2.Mcu.UserName="+reference, "CONF2.Mcu.ContextProject=TrustZoneDisabled",
            "CONF2.Mcu.IP1=LPBAM", "CONF2.RCC.HCLKFreq_Value=16000000" });
        var scoped=Stm32LpbamClockSnapshot.Read(multi,reference);
        Check(scoped.IsMultiConfiguration && scoped.Scopes.Count==2 && !scoped.Scopes[0].IsApplication &&
              scoped.Scopes[0].Fields["RCC.HCLKFreq_Value"]=="160000000" && scoped.Scopes[1].IsApplication &&
              scoped.Scopes[1].Name=="PWMGen" && scoped.Scopes[1].Fields["RCC.HCLKFreq_Value"]=="16000000",
              "main and named LPBAM clock values stay isolated, including with a blank MultiConf.Active");
        Check(Stm32LpbamClockSnapshot.Read(multi.Replace("CONF2.ConfName=PWMGen","CONF2.ConfName=Unknown"),reference)
              is { IsMultiConfiguration:true, Scopes.Count:0 } &&
              Stm32LpbamClockSnapshot.Read(multi,"STM32F407VGTx").Scopes.Count==0 &&
              Stm32LpbamClockSnapshot.Read(multi.Replace("TrustZoneDisabled","TrustZoneEnabled"),reference).Scopes.Count==0 &&
              !Stm32LpbamClockSnapshot.Read("Mcu.UserName="+reference,reference).IsMultiConfiguration,
              "unknown or other-device scopes are not guessed; ordinary projects keep the normal clock page");
        string? install = Stm32OfficialDatabase.DiscoverInstallation();
        if (install is null) { Console.WriteLine("SKIP: STM32CubeMX not installed; cannot audit local project contexts."); return passed; }
        var db = Stm32OfficialDatabase.Open(install);
        var engine = new Stm32CubeMxEngine(db);
        Stm32DeviceEntry Find(string reference) => db.Entries.First(x => x.ReferenceName == reference);
        var u = Find("STM32U535CBTx");
        var f = Find("STM32F407VGTx");
        var n = Find("STM32N657Z0HxQ");
        var uDevice = db.LoadDevice(u);
        var nDevice = db.LoadDevice(n);
        Check(Stm32OfficialTrustZone.RequiresChoice(uDevice) && !Stm32OfficialTrustZone.RequiresChoice(nDevice)
              && !Stm32OfficialTrustZone.RequiresChoice(db.LoadDevice(f)), "U535 has a TrustZone choice; F407 and secure-only N6 do not");
        Check(Stm32OfficialTrustZone.CanSeedContext(nDevice)
              && Stm32OfficialTrustZone.AvailableContexts(nDevice).ToHashSet().SetEquals(["FullSecure","SecureNSecure"]), "N6 exposes its two actual secure project layouts");
        var unset = Stm32OfficialProjectStore.Create(u);
        var blocked = await engine.ValidateAsync(unset);
        Check(!blocked.Succeeded && blocked.Log.Length == 0 && blocked.Errors.Any(m => m.Contains("未启动")), "missing context stops before Java starts");
        var invalid = Stm32OfficialProjectStore.Create(n); invalid.TrustZoneMode = Stm32TrustZoneProjectMode.WithoutTrustZone;
        var invalidResult = await engine.ValidateAsync(invalid);
        Check(!invalidResult.Succeeded && invalidResult.Log.Length == 0, "N6 never treats a disable flag as a valid layout");
        string Minimal(string reference, string? context) => "File.Version=6\nMcu.UserName=" + reference + "\n" + (context is null ? "" : "Mcu.ContextProject="+context+"\n");
        foreach (string? context in new[] { null, "unknown", Stm32OfficialTrustZone.EnabledContext })
        {
            var imported = Stm32OfficialProjectStore.Create(u);
            imported.InitialIoc = Minimal(u.ReferenceName, context);
            imported.TrustZoneMode = Stm32TrustZoneProjectMode.WithoutTrustZone;
            var bad = await engine.ValidateAsync(imported);
            Check(!bad.Succeeded && bad.Log.Length == 0, "unknown/missing/contradictory imported context is preserved without launching CubeMX: " + (context ?? "missing"));
        }
        var legacy = Stm32OfficialProjectStore.Clone(unset);
        legacy.VerifiedIoc = Minimal(u.ReferenceName, Stm32OfficialTrustZone.EnabledContext);
        legacy.VerifiedFingerprint = Stm32OfficialProjectStore.Fingerprint(legacy);
        Check(Stm32OfficialTrustZone.ReadSavedContext(legacy, uDevice) == Stm32OfficialTrustZone.EnabledContext,
            "a current same-device legacy snapshot can retain a previously explicit project layout");
        legacy.Name += "_changed";
        Check(Stm32OfficialTrustZone.ReadSavedContext(legacy, uDevice) is null &&
              Stm32OfficialTrustZone.ReadSavedContext(legacy, nDevice) is null, "stale or other-device snapshots cannot select a security context");
        var copy = Stm32OfficialProjectStore.Clone(unset);
        copy.TrustZoneMode = Stm32TrustZoneProjectMode.WithTrustZone;
        Check(Stm32OfficialProjectStore.Fingerprint(unset) != Stm32OfficialProjectStore.Fingerprint(copy) &&
              Stm32OfficialProjectStore.Clone(copy).TrustZoneMode == copy.TrustZoneMode, "context is persisted and participates in verified-project identity");
        if (!runOfficial) return passed;
        Directory.CreateDirectory(output);
        foreach (var pair in new[] { (u, "TrustZoneEnabled", 2), (u, "TrustZoneDisabled", 1), (n, "SecureNSecure", 4), (n, "FullSecure", 3) })
        {
            var (entry, ctx, count) = pair;
            var p = Stm32OfficialProjectStore.Create(entry);
            if (ctx == Stm32OfficialTrustZone.EnabledContext || ctx == Stm32OfficialTrustZone.DisabledContext)
                p.TrustZoneMode = Stm32OfficialTrustZone.ReadChoice("Mcu.ContextProject=" + ctx);
            else p.ContextProjectName = ctx;
            var run = await engine.ValidateAsync(p);
            if (!run.Succeeded) Console.WriteLine(string.Join("\n", run.Errors));
            var values = Stm32IocDocument.Parse(run.Ioc);
            bool countOk = count == 1
                ? (!values.TryGetValue("Mcu.ContextNb", out var v) || v=="1") && !values.ContainsKey("CortexM33S.IPs")
                : values.TryGetValue("Mcu.ContextNb", out var v2) && v2 == count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check(run.Succeeded && Stm32OfficialTrustZone.ReadContext(run.Ioc) == ctx && countOk
                && Stm32IocDocument.MatchesReference(values, entry.ReferenceName), "real CubeMX round-trips " + entry.ReferenceName + " " + ctx + " and actual context count");
            var path = Path.Combine(output, entry.ReferenceName + "-" + ctx + ".ioc");
            await File.WriteAllTextAsync(path, run.Ioc);
            var imported = Stm32OfficialProjectStore.ImportIoc(path, db);
            Check((imported.TrustZoneMode.HasValue ? Stm32OfficialTrustZone.ContextFor(imported.TrustZoneMode.Value) : imported.ContextProjectName) == ctx,
                "import preserves official context " + ctx);
        }
        var hse = Stm32OfficialProjectStore.Create(f);
        hse.Actions.Add(new(Stm32OfficialActionKind.Mode, "RCC", "HSE-External-Oscillator"));
        hse.Actions.Add(new(Stm32OfficialActionKind.IpParameter, "RCC", "HSE_VALUE", "8000000"));
        hse.Actions.Add(new(Stm32OfficialActionKind.Clock, "SysClkSource", "", "1"));
        var crystal = await engine.ValidateAsync(hse);
        if (!crystal.Succeeded) Console.WriteLine(string.Join("\n", crystal.Errors));
        var clock = Stm32IocDocument.Parse(crystal.Ioc);
        Check(crystal.Succeeded && new[]{"HSE_VALUE","HCLKFreq_Value","SYSCLKFreq_VALUE","APB1Freq_Value"}.All(key => Stm32IocDocument.GetValue(clock, "RCC."+key) == "8000000"),
            "real F407 clock snapshot recomputes SYSCLK, HCLK and APB1 from an 8 MHz external crystal");
        return passed;
    }
}
