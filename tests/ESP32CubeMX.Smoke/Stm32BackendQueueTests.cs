using System.Diagnostics;
using System.Reflection;
using ESP32CubeMX.Core;

internal static class Stm32BackendQueueTests
{
    // Use only a fresh test path, never the real per-user CubeMX lease or an installed MCU.
    internal static async Task HoldAsync(string dir)
    {
        using var h=new FileStream(Path.Combine(dir,"queue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Console.WriteLine("READY");Console.Out.Flush();
        var sw=Stopwatch.StartNew();
        while(!File.Exists(Path.Combine(dir,"release")) && sw.Elapsed<TimeSpan.FromSeconds(30)) await Task.Delay(40);
    }

    internal static async Task<int> RunAsync(string dir)
    {
        if(!OperatingSystem.IsWindows())return 0;
        dir=Path.Combine(dir,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var pi=new ProcessStartInfo(Environment.ProcessPath??throw new InvalidOperationException("No runner")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        if(string.Equals(Path.GetFileNameWithoutExtension(pi.FileName),"dotnet",StringComparison.OrdinalIgnoreCase))pi.ArgumentList.Add(typeof(Stm32BackendQueueTests).Assembly.Location);
        pi.ArgumentList.Add(dir);pi.ArgumentList.Add("--backend-queue-hold");
        using var child=Process.Start(pi)??throw new IOException("Cannot start second test process");
        var method=typeof(Stm32CubeMxEngine).GetMethod("AcquireBackendLeaseAsync",BindingFlags.NonPublic|BindingFlags.Static)??throw new MissingMethodException();
        Task<FileStream> Acquire(TimeSpan timeout, Action<string>? status, CancellationToken ct)=>(Task<FileStream>)method.Invoke(null,[Path.Combine(dir,"queue.lock"),timeout,status,ct])!;
        int passed=0;
        void Check(bool ok,string what){if(!ok)throw new Exception(what);passed++;Console.WriteLine("PASS: "+what);}
        try
        {
            Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10))=="READY","independent Windows process holds isolated backend lease");
            int notices=0;
            var pending=Acquire(TimeSpan.FromSeconds(10), _=>Interlocked.Increment(ref notices),CancellationToken.None);
            await Task.Delay(235);
            Check(!pending.IsCompleted && notices==1,"second process queues instead of starting a concurrent official backend");
            using var cancel=new CancellationTokenSource(175);
            try{using var unexpected=await Acquire(TimeSpan.FromSeconds(5),null,cancel.Token);throw new Exception("Cancellation ignored");}
            catch(OperationCanceledException){Check(true,"a queued backend operation can be cancelled");}
            try{using var unexpected=await Acquire(TimeSpan.FromMilliseconds(200),null,CancellationToken.None);throw new Exception("Timeout ignored");}
            catch(IOException ex) when(ex.Message.Contains("超时",StringComparison.Ordinal)){Check(true,"a stuck backend cannot queue the other instance indefinitely");}
            await File.WriteAllTextAsync(Path.Combine(dir,"release"),"");
            using var lease=await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.CanRead && notices==1,"queued operation automatically acquires the released Windows handle");
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(dir,"release"),"");
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        }
        return passed;
    }
}
