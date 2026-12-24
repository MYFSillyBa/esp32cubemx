namespace ESP32CubeMX.Core;

public sealed record Stm32PeripheralModeRequest(string Instance,string Mode);

public sealed partial class Stm32CubeMxEngine
{
    /// <summary>Apply multiple ordinary peripheral enable choices in one official script.
    /// No partial result is published. Existing protected pins and non-target modes must survive.</summary>
    public async Task<Stm32PeripheralModeChange> ChangePeripheralModesAsync(Stm32OfficialProject project,
        IReadOnlyList<Stm32PeripheralModeRequest> requests,Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(project);
        Stm32PeripheralModeChange Error(string message,string log="")=>new(false,null,log,[message]);
        if(requests is null||requests.Count is <1 or >32)return Error("Choose between 1 and 32 ordinary peripheral modes.");
        var candidate=Stm32OfficialProjectStore.Clone(project);
        var device=ResolveDevice(candidate);
        var targets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var request in requests)
        {
            if(request is null||string.IsNullOrWhiteSpace(request.Instance)||string.IsNullOrWhiteSpace(request.Mode))
                return Error("A batch requires an explicit enabled mode for each peripheral.");
            var ip=device.Peripherals.FirstOrDefault(p=>p.Instance.Equals(request.Instance,StringComparison.OrdinalIgnoreCase));
            if(ip is null||!CanAddressPinToken(ip.Instance))return Error($"Unknown or unsupported peripheral: {request.Instance}.");
            if(!CanBatchMode(ip))return Error($"System peripheral {ip.Instance} requires its independent official controls.");
            var mode=Stm32OfficialPeripheralEditing.Modes(_db,ip).FirstOrDefault(m=>m.Equals(request.Mode,StringComparison.OrdinalIgnoreCase));
            if(mode is null)return Error($"Mode {request.Mode} is not declared for {ip.Instance}.");
            if(!targets.TryAdd(ip.Instance,mode))return Error($"Peripheral {ip.Instance} appears more than once in this batch.");
        }

        var log="";
        string baseline;
        bool current=Stm32OfficialPeripheralEditing.IsVerified(candidate)&&candidate.Actions.Count==0;
        if(current)baseline=candidate.VerifiedIoc;
        else
        {
            var prior=await ValidateAsync(candidate,progress,cancellationToken).ConfigureAwait(false);
            log=prior.Log;
            if(!prior.Succeeded)return new(false,null,log,prior.Errors);
            baseline=prior.Ioc;
        }
        if(Stm32LpbamClockSnapshot.Read(baseline,device.Entry.ReferenceName).IsMultiConfiguration)
            return Error("Multi-configuration projects require separate official context validation.",log);

        var targetNames=targets.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(candidate,baseline);
        var beforeValues=Stm32IocDocument.Parse(baseline);
        // A legacy pending clock edit must be verified into the baseline before rebasing it.
        var requestedBefore=new Dictionary<string,Stm32OfficialAction>(StringComparer.OrdinalIgnoreCase);
        foreach(var prior in candidate.Actions)
            if(Stm32ClockReadback.TryExpected(prior,out var field,out _))requestedBefore[field]=prior;
        var clockFields=Stm32ClockReadback.Fields(baseline);
        foreach(var prior in requestedBefore.Values)
            if(Stm32ClockReadback.Verify(prior,clockFields) is string mismatch)return Error(mismatch,log);
        var otherNames=Stm32OfficialPeripheralEditing.ActiveInstances(beforeValues)
            .Concat(candidate.ConfirmedPeripheralModes?.Keys??Enumerable.Empty<string>())
            .Where(name=>!targetNames.Contains(name)&&CanAddressPinToken(name)&&
                // MEMORYMAP describes the current application region; the public mode query
                // explicitly returns KO for that pseudo-IP even though its XML has CurAppReg.
                !name.Equals("MEMORYMAP",StringComparison.OrdinalIgnoreCase)&&
                device.Peripherals.Any(p=>p.Instance.Equals(name,StringComparison.OrdinalIgnoreCase)&&
                     Stm32OfficialPeripheralEditing.Modes(_db,p).Count>0))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var otherExpected=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        var beforeQueries=new List<string>();
        foreach(var ip in otherNames)
        {
            var expected=current?candidate.ConfirmedPeripheralModes?.FirstOrDefault(k=>k.Key.Equals(ip,StringComparison.OrdinalIgnoreCase)).Value:null;
            if(expected is not null)otherExpected[ip]=expected;
            else beforeQueries.Add(ip);
        }
        string? Query(IEnumerable<string> names)
        {
            var commands=names.Select(n=>"get mode active "+n).ToArray();
            return commands.Length>0?string.Join('\n',commands):null;
        }
        var allQueries=targets.Keys.Concat(otherNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        candidate.InitialIoc=baseline;
        candidate.Actions.Clear();
        candidate.VerifiedIoc="";
        candidate.VerifiedFingerprint="";
        candidate.ConfirmedPeripheralModes=new(StringComparer.OrdinalIgnoreCase);
        candidate.Actions.AddRange(targets.Select(item=>new Stm32OfficialAction(Stm32OfficialActionKind.Mode,item.Key,item.Value)));

        var result=await ValidateCoreAsync(candidate,Query(allQueries),progress,cancellationToken,
            preQuery:Query(beforeQueries)).ConfigureAwait(false);
        log+="\n"+result.Log;
        if(!result.Succeeded)return new(false,null,log,result.Errors);
        foreach(var (ip,mode) in targets)
        {
            if(!TryActiveModeResponse(result.QueryLines,ip,[],out var active) ||
                !active.Contains(mode,StringComparer.OrdinalIgnoreCase))
                return Error($"CubeMX did not confirm {ip}: {mode}. The entire batch was rejected.",log);
            candidate.ConfirmedPeripheralModes[ip]=active.ToArray();
        }
        foreach(var ip in otherNames)
        {
            IReadOnlyList<string> activeAfter;
            if(otherExpected.TryGetValue(ip,out var expected))
            {
                if(!TryActiveModeResponse(result.QueryLines,ip,[],out activeAfter)||
                   !expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(activeAfter))
                    return Error($"Batch would change an existing mode of {ip}. No changes were applied.",log);
            }
            else
            {
                if(!TryBeforeAfterModeResponse(result.QueryLines,ip,[],out var activeBefore,out activeAfter)||
                    !activeBefore.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(activeAfter))
                    return Error($"CubeMX did not preserve both official mode reports for {ip}. No changes were applied.",log);
            }
            candidate.ConfirmedPeripheralModes[ip]=activeAfter.ToArray();
        }
        var conflicts=Stm32OfficialPeripheralEditing.CheckBatchTransition(project,device,targetNames,baseline,result.Ioc,auto);
        if(conflicts.Count>0)return new(false,null,log,conflicts);
        candidate.AutomaticPeripheralPins=Stm32OfficialPeripheralEditing.TrackBatchTransition(device,targetNames,baseline,result.Ioc,auto);
        candidate.InitialIoc=result.Ioc;
        candidate.Actions.Clear();
        candidate.VerifiedIoc=result.Ioc;
        candidate.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(candidate);
        return new(true,candidate,log,[]);
    }

    public static bool CanBatchMode(Stm32OfficialIp ip)
    {
        static bool Specialized(string name)
        {
            if(name.StartsWith("DMA2D",StringComparison.OrdinalIgnoreCase))return false;
            // Match System Core category and exclude middleware whose official enable may involve
            // package/license/resource dependencies rather than an ordinary on-chip peripheral.
            return new[]{"GPIO","SYS","RCC","PWR","NVIC","DMA","BDMA","MDMA","GPDMA","LPDMA","CORTEX","EXTI",
                "DBG","DEBUG","MEMORYMAP","CACHE","ICACHE","DCACHE","GTZC","SAU","MPU","FLASH","HSEM","BSEC",
                "FREERTOS","THREADX","AZURE","USB_DEVICE","USB_HOST","USBX","FATFS","FILEX",
                "LWIP","NETX","TOUCHGFX","MBEDTLS","OPENAMP","PDM2PCM","X-CUBE"}.Any(prefix=>name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
        }
        return CanAddressPinToken(ip.Instance)&&!Specialized(ip.Name)&&!Specialized(ip.Instance);
    }
}
