using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Updater;

public sealed record ReleaseUpdate(string Tag, Version Version, string Notes, bool ForceUpdate, long Size, string Sha256, bool PreferMirror)
{
    public bool HasInstaller => Size > 0 && Sha256 is not null && Regex.IsMatch(Sha256, "^[a-fA-F0-9]{64}$");
}

public sealed record UpdateCheckProgress(int Completed,string Source,bool Reachable);

public sealed class UpdateManager : IDisposable
{
    public const string GitHub = "https://github.com/MYFSillyBa/esp32cubemx";
    public const string Gitee = "https://gitee.com/myfsillyb/esp32cubemx";
    public const string InstallerAsset = "ESP32CubeMX-Setup.exe";
    private const string ForceMarker = "<!-- esp32cubemx:force-update -->";
    private readonly Version installed;
    private readonly string home;
    private readonly HttpClient client;
    private Settings settings;
    private sealed class Settings
    {
        public bool StartupCheckEnabled { get; set; } = true;
        public ReleaseUpdate? Scheduled { get; set; }
        public ReleaseUpdate? Installing { get; set; }
    }
    private sealed record MirrorManifest(string tag, long size, string sha256, string? notes, bool force_update);
    private sealed record GitHubRelease(string tag_name, string? body, bool draft, bool prerelease, Asset[]? assets);
    private sealed record Asset(string name, string state, long size, string? digest);

    public UpdateManager(Version installedVersion,string? dataDirectory=null,HttpMessageHandler? handler=null)
    {
        installed = new(installedVersion.Major,installedVersion.Minor,Math.Max(0,installedVersion.Build));
        home = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ESP32CubeMX","Updates");
        client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect=false }) { Timeout=Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize=1024*1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ESP32CubeMX/"+installed);
        try { settings=File.Exists(SettingsPath)?JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))??new():new(); }
        catch (JsonException) { settings=new(); }
        if(settings.Scheduled is { } scheduled && (scheduled.Version<=installed || !IsValid(scheduled))) { settings.Scheduled=null;Save(); }
    }

    private string SettingsPath => Path.Combine(home,"state.json");
    public bool StartupCheckEnabled { get=>settings.StartupCheckEnabled; set {settings.StartupCheckEnabled=value;Save();} }
    public ReleaseUpdate? Scheduled => settings.Scheduled;
    public bool HasCompletedUpdate => settings.Installing is { } pending && installed>=pending.Version;
    public string? CompletedUpdateNotes => HasCompletedUpdate?settings.Installing?.Notes:null;
    public void AcknowledgeCompletedUpdate(){settings.Installing=null;Save();}
    public void Schedule(ReleaseUpdate release){if(!IsValid(release)||release.Version<=installed)throw new ArgumentException("无效的更新。");settings.Scheduled=release;Save();}
    public void ClearScheduled(){settings.Scheduled=null;Save();}

    private void Save()
    {
        Directory.CreateDirectory(home);
        string temp=SettingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(settings));File.Move(temp,SettingsPath,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public async Task<ReleaseUpdate?> CheckStartupAsync(CancellationToken token=default)
    {
        if(Scheduled is { } queued && queued.Version>installed && IsValid(queued))return queued;
        var release=await CheckAsync(token);
        return StartupCheckEnabled||release?.ForceUpdate==true?release:null;
    }

    public async Task<ReleaseUpdate?> CheckAsync(CancellationToken token=default,IProgress<UpdateCheckProgress>? progress=null)
    {
        var mirror=CheckMirror(token);
        var github=CheckGitHub(token);
        var first=await Task.WhenAny(mirror,github);
        bool mirrorFirst=ReferenceEquals(first,mirror);
        if(first.IsCompletedSuccessfully&&!token.IsCancellationRequested)
            progress?.Report(new(1,mirrorFirst?"Gitee":"GitHub",!first.Result.Failed));
        await Task.WhenAll(mirror,github);
        var m=await mirror;var g=await github;
        token.ThrowIfCancellationRequested();
        progress?.Report(new(2,mirrorFirst?"GitHub":"Gitee",!(mirrorFirst?g:m).Failed));
        if(m.Failed&&g.Failed)throw new IOException("GitHub 与 Gitee 更新服务暂时无法访问或返回无效发布信息，无法确认是否有新版本。");
        if(m.Release is { HasInstaller:true } mirrored && g.Release is { HasInstaller:true } official &&
           mirrored.Version>installed && mirrored.Version == official.Version &&
           (!mirrored.Sha256.Equals(official.Sha256,StringComparison.OrdinalIgnoreCase) || mirrored.Size != official.Size))
            return official;
        var update=new[]{m.Release,g.Release}
            .Where(r=>r is not null&&r.Version>installed)
            .OrderByDescending(r=>r!.Version).ThenByDescending(r=>r!.HasInstaller).ThenByDescending(r=>r!.PreferMirror).FirstOrDefault();
        // An older or matching version from only one source cannot establish that we're up to date.
        if(update is null&&(m.Failed||g.Failed))
            throw new IOException(m.Failed
                ?"Gitee 更新服务暂时无法访问或返回无效发布信息。GitHub 暂未发现新版本，无法确认是否已是最新版本。"
                :"GitHub 更新服务暂时无法访问或返回无效发布信息。Gitee 暂未发现新版本，无法确认是否已是最新版本。");
        return update;
    }

    private async Task<(ReleaseUpdate? Release,bool Failed)> CheckMirror(CancellationToken token)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response=await Get(new Uri(Gitee+"/raw/main/updates/latest.json"),HttpCompletionOption.ResponseContentRead,timeout.Token);
            if(response.StatusCode==HttpStatusCode.NotFound)return(null,true);
            var manifest=await response.Content.ReadFromJsonAsync<MirrorManifest>(cancellationToken:timeout.Token);
            if(manifest is null)return(null,true);
            var update=Create(manifest.tag,manifest.notes,manifest.force_update,manifest.size,manifest.sha256,true);
            return(update,update is null);
        }
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException or IOException or JsonException){return(null,true);}
    }

    private async Task<(ReleaseUpdate? Release,bool Failed)> CheckGitHub(CancellationToken token)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response=await Get(new Uri("https://api.github.com/repos/MYFSillyBa/esp32cubemx/releases/latest"),HttpCompletionOption.ResponseContentRead,timeout.Token);
            if(response.StatusCode==HttpStatusCode.NotFound)return(null,true);
            var release=await response.Content.ReadFromJsonAsync<GitHubRelease>(cancellationToken:timeout.Token);
            if(release is null||release.draft||release.prerelease)return(null,true);
            var asset=release.assets?.FirstOrDefault(a=>a.name==InstallerAsset&&a.state=="uploaded"&&a.digest?.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)==true);
            string notes=release.body??"";
            bool force=notes.Contains(ForceMarker,StringComparison.Ordinal);
            var update=Create(release.tag_name,notes.Replace(ForceMarker,"").Trim(),force,asset?.size??0,asset?.digest?[7..]??"",false);
            return(update,update is null);
        }
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException or IOException or JsonException){return(null,true);}
    }

    private ReleaseUpdate? Create(string? tag,string? notes,bool force,long size,string? hash,bool mirror)
    {
        if(tag is null||!Regex.IsMatch(tag,@"^[vV]?\d+\.\d+\.\d+$")||!Version.TryParse(tag.TrimStart('v','V'),out var version))return null;
        var update=new ReleaseUpdate(tag,version,notes??"",force,size,hash??"",mirror);
        return mirror&&!IsValid(update)?null:update;
    }

    private static bool IsValid(ReleaseUpdate release)=>release.HasInstaller&&release.Size<=1024L*1024*1024&&Regex.IsMatch(release.Tag,@"^[vV]?\d+\.\d+\.\d+$")&&Version.TryParse(release.Tag.TrimStart('v','V'),out var version)&&version==release.Version;
    public static bool Verify(ReleaseUpdate release,string path)
    {
        if(!IsValid(release)||!File.Exists(path))return false;
        try{using var stream=File.OpenRead(path);return stream.Length==release.Size&&Convert.ToHexString(SHA256.HashData(stream)).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase);}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }

    public async Task<string> DownloadAsync(ReleaseUpdate release,IProgress<long>? progress=null,CancellationToken token=default)
    {
        if(!IsValid(release)||release.Version<=installed)throw new ArgumentException("更新安装包信息不完整。");
        string folder=Path.Combine(home,release.Version.ToString(3));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,InstallerAsset);
        if(Verify(release,path)){progress?.Report(release.Size);return path;}
        var sites=release.PreferMirror?new[]{Gitee,GitHub}:new[]{GitHub,Gitee};
        Exception? last=null;
        foreach(var site in sites)
        {
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromMinutes(10));
                using var response=await Get(new Uri(site+"/releases/download/"+Uri.EscapeDataString(release.Tag)+"/"+InstallerAsset),HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                response.EnsureSuccessStatusCode();
                await using(var stream=await response.Content.ReadAsStreamAsync(timeout.Token))
                await using(var target=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                {
                    byte[] buffer=new byte[65536];long bytes=0;
                    while(true)
                    {
                        int n=await stream.ReadAsync(buffer,timeout.Token);if(n==0)break;
                        bytes+=n;if(bytes>release.Size)throw new IOException("下载包大小与发布记录不符。");
                        await target.WriteAsync(buffer.AsMemory(0,n),timeout.Token);progress?.Report(bytes);
                    }
                }
                if(!Verify(release,temporary))throw new IOException("更新 SHA-256 或大小校验失败。");
                File.Move(temporary,path,true);
                if(OperatingSystem.IsWindows())try{File.WriteAllText(path+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");}catch(IOException){}
                return path;
            }
            catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException){token.ThrowIfCancellationRequested();last=ex;progress?.Report(0);}
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        throw new IOException("更新下载失败，两个平台均不可用。",last);
    }

    public void Install(ReleaseUpdate release,string installerPath)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("当前更新安装包适用于 Windows。");
        if(!Verify(release,installerPath))throw new IOException("安装前校验失败。");
        string current=AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if(!File.Exists(Path.Combine(current,"ESP32CubeMX.exe")))throw new IOException("当前安装位置无有效程序。");
        settings.Installing=release;settings.Scheduled=null;Save();
        try
        {
            var psi=new ProcessStartInfo(installerPath){UseShellExecute=true,Arguments="/S /UPDATEPID="+Environment.ProcessId+" /D="+current};
            Process.Start(psi);
        }
        catch{settings.Installing=null;settings.Scheduled=release;Save();throw;}
    }

    private async Task<HttpResponseMessage> Get(Uri uri,HttpCompletionOption completion,CancellationToken token)
    {
        for(int redirect=0;redirect<5;redirect++)
        {
            if(!Allowed(uri))throw new IOException("更新服务器地址或跳转无效。");
            var response=await client.GetAsync(uri,completion,token);
            if(response.IsSuccessStatusCode||response.StatusCode==HttpStatusCode.NotFound)return response;
            using(response)
            {
                if((int)response.StatusCode<300||(int)response.StatusCode>=400)response.EnsureSuccessStatusCode();
                if(response.Headers.Location is not Uri next)throw new IOException("更新跳转缺少地址。");
                uri=new Uri(uri,next);
            }
        }
        throw new IOException("更新服务器跳转过多。");
    }

    private static bool Allowed(Uri uri)=>uri.Scheme=="https"&&uri.IsDefaultPort&&string.IsNullOrEmpty(uri.UserInfo)&&
        (uri.Host is "api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "gitee.com" or "foruda.gitee.com" or "giteeusercontent.com" || uri.Host.EndsWith(".giteeusercontent.com",StringComparison.Ordinal));
    public void Dispose()=>client.Dispose();
}
