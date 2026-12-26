using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

public sealed record Stm32SupportPackageVersion(string Family,string Id,string Version,bool Installed,bool Bundled,bool Available,string Source,string Kind,long? Size,string Notes,string State);
public sealed record Stm32SupportPackageProgress(string Message,long BytesReceived,long? TotalBytes);

/// <summary>Manages only SECubemx-owned packages. Official external repositories and bundled
/// descriptor packs are discovered read-only. No vendor executable is launched.</summary>
public sealed class Stm32SupportPackageManager
{
    private const string FirmwareUrl="https://sw-center.st.com/packs/resource/firmware/";
    private const long MaxDownload=3L*1024*1024*1024,MaxExpanded=10L*1024*1024*1024;
    private static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    private static readonly Regex FirmwareToken=new(@"^FW\.([A-Z][A-Z0-9]{0,6})\.(\d+\.\d+\.\d+)$",RegexOptions.CultureInvariant);
    private static readonly Regex Segment=new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$",RegexOptions.CultureInvariant);
    private static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromMinutes(15)};
    private readonly string root;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Id,string Version),(bool Available,string State,long? Bytes)> probes=new();
    private const string TrustedDfpManifestSha="45ACE600A046B7AD5A0E865D84E0EF69292117D1B5E16F6F1AAFBE06DCC1798D";
    private sealed record Offer(Stm32SupportPackageVersion Row,string? Md5,string? Commit);
    private sealed record Receipt(int Schema,string Family,string Id,string Version,string Kind,string Source,string Sha256,string RootName,string Notes);
    private sealed record DfpSpec(string Id,string Family,string Version,string Commit,IReadOnlyDictionary<string,string> Files);
    public Stm32SupportPackageManager(string? root=null)
    {
        this.root=Path.GetFullPath(root??Environment.GetEnvironmentVariable("SECUBEMX_SUPPORT_PACKAGES_PATH")??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SECubemx","SupportPackages"));
    }
    private static string[] DfpRoots() => new[]{Environment.GetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH"),Path.Combine(AppContext.BaseDirectory,"data","stm32-hal2")}
        .Where(p=>!string.IsNullOrWhiteSpace(p)&&Directory.Exists(p)).Select(p=>Path.GetFullPath(p!)).Distinct(Eq).ToArray();
    private static string[] ExternalRepositories() => new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"STM32Cube","Repository"),
        Environment.GetEnvironmentVariable("STM32CUBE_F4_REPOSITORY"),@"C:\STM32Cube_FW",@"D:\STM32Cube_FW"}
        .Where(p=>!string.IsNullOrWhiteSpace(p)&&Directory.Exists(p)).Select(p=>Path.GetFullPath(p!)).Distinct(Eq).ToArray();
    private static string FamilyName(string family)=>family.StartsWith("STM32",StringComparison.OrdinalIgnoreCase)?family.ToUpperInvariant():"STM32"+family.ToUpperInvariant();
    private static bool Reparse(string p)=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0;
    private static string Child(string dir,string name)
    {
        if(!Segment.IsMatch(name)||name is "." or ".."||name.EndsWith('.')||name.EndsWith(' '))
            throw new InvalidDataException("Invalid managed package identity.");
        string p=Path.GetFullPath(Path.Combine(dir,name));
        if(!p.StartsWith(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Managed package path is outside repository.");
        return p;
    }
    private static void CheckLinks(string p)
    {
        for(string? x=Path.GetFullPath(p);x!=null;x=Path.GetDirectoryName(x))
            if((Directory.Exists(x)||File.Exists(x))&&Reparse(x))throw new InvalidDataException("Symbolic links/junctions are not permitted in managed packages.");
    }
    private static XDocument Xml(string file)
    {
        if(new FileInfo(file).Length>16*1024*1024)throw new InvalidDataException("Package manifest too large.");
        using var r=XmlReader.Create(file,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=16*1024*1024});
        return XDocument.Load(r);
    }
    private static IEnumerable<DfpSpec> Specs()
    {
        foreach(string dir in DfpRoots())
        {
            string path=Path.Combine(dir,"source-manifest.json");
            if(!File.Exists(path))continue;
            var bytes=File.ReadAllBytes(path);
            // A user-configured search path is not a new source of trusted fingerprints.
            if(!Eq.Equals(Convert.ToHexString(SHA256.HashData(bytes)),TrustedDfpManifestSha))continue;
            using var json=JsonDocument.Parse(bytes);
            foreach(var p in json.RootElement.EnumerateObject())
            {
                string family=p.Name switch {"stm32c5xx-dfp"=>"STM32C5","stm32g5xx-dfp"=>"STM32G5","stm32h7pxx-dfp"=>"STM32H7P",_=>""};
                if(family.Length==0)continue;
                var val=p.Value;
                string commit=val.GetProperty("sourceCommit").GetString()!,version=val.GetProperty("releaseVersion").GetString()!;
                if(!Regex.IsMatch(commit,"^[0-9a-f]{40}$")||!Version.TryParse(version,out _))throw new InvalidDataException("Invalid DFP source manifest.");
                var hashes=val.GetProperty("sha256").EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value.GetString()!,StringComparer.Ordinal);
                yield return new(p.Name,family,version,commit,hashes);
            }
            yield break;
        }
    }
    private static Stm32SupportPackageVersion Row(string family,string id,string version,string kind,bool installed,bool bundled,bool available,string source,long? bytes,string notes,string state)
        =>new(family,id,version,installed,bundled,available,source,kind,bytes,notes,state);
    private static Offer? FirmwareOffer(string token,string? md5,string? size)
    {
        var m=FirmwareToken.Match(token);
        if(!m.Success||md5 is null||!Regex.IsMatch(md5,"^[a-fA-F0-9]{32}$"))return null;
        string fam=m.Groups[1].Value,version=m.Groups[2].Value;
        // MCU-style complete HAL + CMSIS repositories only (MP packages have other structures).
        if(fam.StartsWith("MP",StringComparison.Ordinal))return null;
        string url=FirmwareUrl+"stm32cube_fw_"+fam.ToLowerInvariant()+"_v"+version.Replace(".","")+".zip";
        long? bytes=null;var sz=Regex.Match(size??"",@"^([0-9.]+)\s*MB$",RegexOptions.IgnoreCase);
        if(sz.Success&&decimal.TryParse(sz.Groups[1].Value,NumberStyles.Number,CultureInfo.InvariantCulture,out var n))bytes=(long)(n*1024*1024);
        return new(Row(FamilyName(fam),"STM32Cube_FW_"+fam,version,"Firmware",false,false,true,url,bytes,
            "ST 官方完整固件包；发布目录 MD5 用于完整性校验，不是签名。具体型号的工程生成能力需另行验证。","可安装"),md5,null);
    }
    // Small factual fallback inventory: released base versions and published archive checksums
    // observed in the ST updater index; no license/firmware/archive content is redistributed.
    private const string Seed="""
FW.C0.1.4.0|70b5993959ef6d4e2032faf5d2d7a868|147 MB
FW.F0.1.11.0|9301a764a7055d874f2b28ab6c62c826|108 MB
FW.F1.1.8.0|9d5ea64a30d148d94f470468158c9b27|109 MB
FW.F2.1.9.0|915a60dac739d453a2eb182ea7a325ba|103 MB
FW.F3.1.11.0|797d6e558d70a8e8b7b8dc90b3498cd2|148 MB
FW.F4.1.28.0|f9a3d84b39aa9b1ed76c58a44f28b417|611 MB
FW.F7.1.17.0|d9f3a24b46dc69de22643c413914c7a2|1157.12 MB
FW.G0.1.6.0|39b792367ae4fff2cf19f778e11cfc59|203 MB
FW.G4.1.6.0|705d954a97fbe058b40b5ef87ac34050|203 MB
FW.H5.1.6.0|4f8eeaa45a969283d2f965852a42e08a|242 MB
FW.H7.1.13.0|7d6fadd8e8a547741e149b6e54973ee5|584 MB
FW.H7RS.1.3.0|c5af0ae15b2f3a54512685d842cd3fec|89.5 MB
FW.L0.1.12.0|c10b0c42562684ef69b658b45bb53da0|76.9 MB
FW.L1.1.10.0|516bad74632a4b607049f6c084c0886e|80.5 MB
FW.L4.1.18.0|d4a7cd8bafb1cf0a3ea49efd35a0fc22|727 MB
FW.L5.1.6.0|1076ff4960609e1d3448f6b0d1364497|122 MB
FW.N6.1.3.0|0f4b36871b36959081bee48cbfe9b40f|158 MB
FW.U0.1.3.0|5e7dc085d160260a756f73396286ea45|88.6 MB
FW.U3.1.3.0|7ebf93ae916a7078ebb1f8699b976acf|202 MB
FW.U5.1.8.0|42ef96fdb686de039b3cadd514aa9f46|357 MB
FW.WB.1.24.0|e593e27784f2969bebe41a703eca5635|170 MB
FW.WB0.1.4.0|11c83087f56a0b3cf0cee8df43dfb02c|129 MB
FW.WBA.1.9.0|c7fcb715b6765907ab581709f006f3c1|441 MB
FW.WL.1.5.0|5a6cd9fb0a08aceeb679af89f03b2d55|74.4 MB
FW.WL3.1.4.0|34e22238714776095ccf52dc4d930cac|43 MB
""";
    private static IEnumerable<Offer> Offers()
    {
        var known=new Dictionary<(string,string),Offer>();
        foreach(var line in Seed.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            var v=line.Split('|');if(FirmwareOffer(v[0],v[1],v[2]) is {} o)known[(o.Row.Id,o.Row.Version)]=o;
        }
        string programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var index=Path.Combine(programFiles,"STMicroelectronics","STM32Cube","STM32CubeMX","db","plugins","updater","STMUpdaterDefinitions.xml");
        if(File.Exists(index))
        {
            try
            {
                var x=Xml(index);var entries=x.Root?.Element("Firmwares")?.Descendants("PackDescription")??[];
                foreach(var e in entries)
                    if(FirmwareOffer((string?)e.Attribute("Release")??"",(string?)e.Attribute("ReleaseMD5"),(string?)e.Attribute("ReleaseSize")) is {} o)
                        known[(o.Row.Id,o.Row.Version)]=o;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
            { /* Offline release seed remains available; external index is optional. */ }
        }
        foreach(var d in Specs())
        {
            string url="https://codeload.github.com/STMicroelectronics/"+d.Id+"/zip/"+d.Commit;
            var o=new Offer(Row(d.Family,d.Id,d.Version,"DFP",false,false,true,url,null,
                "官方器件描述数据，固定已验证版本并核对所需文件的 SHA256。","可安装"),null,d.Commit);
            known[(d.Id,d.Version)]=o;
        }
        return known.Values;
    }
    private static (string Family,string Id,string Version) FirmwareInfo(string dir)
    {
        CheckLinks(dir);
        var path=Path.Combine(dir,"package.xml"); if(!File.Exists(path))throw new InvalidDataException("固件包缺少官方 package.xml 清单。");
        var x=Xml(path); var p=x.Descendants("PackDescription").SingleOrDefault()??throw new InvalidDataException("Invalid firmware manifest.");
        string token=(string?)p.Attribute("Patch")??(string?)p.Attribute("Release")??"";
        var m=FirmwareToken.Match(token);
        if(!m.Success)throw new InvalidDataException("Unknown STM32 firmware release identity.");
        // Full package including any applied patch, not an incremental overlay.
        string fam=m.Groups[1].Value,v=m.Groups[2].Value;
        string prefix="stm32"+fam.ToLowerInvariant()+"xx";string drivers=Path.Combine(dir,"Drivers");
        string hal=Path.Combine(drivers,"STM32"+fam+"xx_HAL_Driver"),device=Path.Combine(drivers,"CMSIS","Device","ST","STM32"+fam+"xx");
        string[] required=[Path.Combine(hal,"Inc",prefix+"_hal.h"),Path.Combine(hal,"Src",prefix+"_hal.c"),
            Path.Combine(device,"Include",prefix+".h")];
        foreach(string f in required)
        {
            if(!File.Exists(f)||new FileInfo(f).Length<32)throw new InvalidDataException("Incomplete SDK or patch: "+Path.GetFileName(f));
            CheckLinks(f);
        }
        if(!Directory.Exists(Path.Combine(drivers,"CMSIS","Include"))||
            !Directory.EnumerateFiles(Path.Combine(drivers,"CMSIS","Include"),"core_cm*.h").Any())
            throw new InvalidDataException("缺少完整 CMSIS Core。");
        return (FamilyName(fam),"STM32Cube_FW_"+fam,v);
    }
    private static DfpSpec VerifyDfp(string dir)
    {
        var pdsc=Directory.EnumerateFiles(dir,"*.pdsc",SearchOption.TopDirectoryOnly).SingleOrDefault()
            ??throw new InvalidDataException("Missing exact DFP identity.");
        var x=Xml(pdsc);string name=(string?)x.Root?.Element("name")??"",vendor=(string?)x.Root?.Element("vendor")??"";
        string version=(string?)x.Root?.Element("releases")?.Element("release")?.Attribute("version")??"";
        var spec=Specs().SingleOrDefault(s=>s.Id.Replace('-','_')==name&&s.Version==version&&vendor=="STMicroelectronics")
            ??throw new InvalidDataException("此器件支持包版本尚未验证与本软件兼容。");
        foreach(var (relative,expected) in spec.Files)
        {
            var p=SafeArchivePath(dir,relative);
            if(!File.Exists(p))throw new InvalidDataException("Missing audited DFP file: "+relative);
            using var f=File.OpenRead(p);
            if(!Eq.Equals(Convert.ToHexString(SHA256.HashData(f)),expected))throw new InvalidDataException("DFP descriptor hash mismatch: "+relative);
        }
        var catalog=Stm32Hal2Catalog.Open(dir);
        if(catalog.Entries.Count==0||catalog.Entries.Any(e=>!e.Complete))throw new InvalidDataException("DFP cannot be used by the native catalog.");
        return spec;
    }
    private string Location(string id,string version)=>Child(Child(root,id),version);
    private IEnumerable<(Receipt Record,string Data)> Managed(string? kind=null,string? family=null,string? id=null,string? version=null)
    {
        if(!Directory.Exists(root))yield break;
        CheckLinks(root);
        foreach(var idFolder in Directory.EnumerateDirectories(root).Where(p=>!Path.GetFileName(p).StartsWith('.')&&!Reparse(p)))
        foreach(var versionFolder in Directory.EnumerateDirectories(idFolder).Where(p=>!Path.GetFileName(p).StartsWith('.')&&!Reparse(p)))
        {
            Receipt? record=null;string? data=null;
            try
            {
                string marker=Path.Combine(versionFolder,"manifest.json"); if(!File.Exists(marker)||Reparse(marker))continue;
                if(new FileInfo(marker).Length>65536)continue;
                record=JsonSerializer.Deserialize<Receipt>(File.ReadAllText(marker));
                if(record?.Schema!=1||!Eq.Equals(Location(record.Id,record.Version),versionFolder)||record.RootName!="data"||
                    !Regex.IsMatch(record.Sha256??"","^[A-Fa-f0-9]{64}$"))continue;
                if(kind!=null&&record.Kind!=kind||family!=null&&record.Family!=FamilyName(family)||
                    id!=null&&record.Id!=id||version!=null&&record.Version!=version)continue;
                data=Path.Combine(versionFolder,"data");if(!Directory.Exists(data)||Reparse(data))continue;
                if(record.Kind=="Firmware")
                {
                    var actual=FirmwareInfo(data);
                    if((actual.Family,actual.Id,actual.Version)!=(record.Family,record.Id,record.Version))continue;
                }
                else if(record.Kind=="DFP")
                {
                    var actual=VerifyDfp(data);
                    if((actual.Family,actual.Id,actual.Version)!=(record.Family,record.Id,record.Version))continue;
                }
                else continue;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or JsonException or ArgumentException or InvalidOperationException){continue;}
            yield return(record!,data!);
        }
    }
    public string? GetInstalledRoot(string id,string version)=>Managed(id:id,version:version).FirstOrDefault().Data;
    public static IReadOnlyList<string> GetManagedRoots(string kind,string? family=null)
    {
        try { return new Stm32SupportPackageManager().Managed(kind,family).OrderByDescending(m=>Version.Parse(m.Record.Version)).Select(m=>m.Data).ToArray(); }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){return [];}
    }
    public IReadOnlyList<Stm32SupportPackageVersion> Snapshot()
    {
        var rows=Offers().ToDictionary(o=>(o.Row.Id,o.Row.Version),o=>
            probes.TryGetValue((o.Row.Id,o.Row.Version),out var p)?
                o.Row with {Available=p.Available, State=p.State, Size=p.Bytes??o.Row.Size}:o.Row);
        foreach(var dir in ExternalRepositories())
        foreach(var p in Directory.EnumerateDirectories(dir,"STM32Cube_FW_*",SearchOption.TopDirectoryOnly))
        {
            try
            {
                var z=FirmwareInfo(p);
                rows[(z.Id,z.Version)]=Row(z.Family,z.Id,z.Version,"Firmware",true,true,false,p,null,"电脑上已有的完整 SDK，软件只读使用，不会卸载或修改。","外部已安装");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or InvalidOperationException){}
        }
        foreach(var spec in Specs())
        foreach(var dir in DfpRoots())
        {
            var p=Path.Combine(dir,spec.Id);if(!Directory.Exists(p))continue;
            try
            {
                _=VerifyDfp(p);
                rows[(spec.Id,spec.Version)]=Row(spec.Family,spec.Id,spec.Version,"DFP",true,true,false,p,null,"内置已核验器件数据，不可卸载。","内置");
                break;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or JsonException or InvalidOperationException){}
        }
        foreach(var (m,path) in Managed())
            rows[(m.Id,m.Version)]=Row(m.Family,m.Id,m.Version,m.Kind,true,false,false,m.Source,null,m.Notes+"；SHA256="+m.Sha256,"已安装");
        return rows.Values.OrderBy(r=>r.Family,Eq).ThenBy(r=>r.Kind,Eq).ThenByDescending(r=>Version.TryParse(r.Version,out var v)?v:new Version()).ToArray();
    }
    public async Task<IReadOnlyList<Stm32SupportPackageVersion>> RefreshAsync(CancellationToken cancellationToken=default)
    {
        var offers=await Task.Run(()=>Offers().Where(o=>o.Row.Kind=="Firmware")
            .GroupBy(o=>o.Row.Id).Select(g=>g.OrderByDescending(o=>Version.Parse(o.Row.Version)).First()).ToArray(),cancellationToken).ConfigureAwait(false);
        // ST's public release index URL has not been verified. Re-scan the local
        // vendor index/known release inventory and probe only the newest known base
        // archive per series. Never call that the newest version available from ST.
        await Parallel.ForEachAsync(offers,new ParallelOptions{MaxDegreeOfParallelism=8,CancellationToken=cancellationToken},async (o,ct)=>
        {
            using var limited=CancellationTokenSource.CreateLinkedTokenSource(ct);limited.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                using var request=new HttpRequestMessage(HttpMethod.Head,AllowedUrl(o.Row.Source));
                using var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limited.Token).ConfigureAwait(false);
                string? media=response.Content.Headers.ContentType?.MediaType;
                bool zip=response.IsSuccessStatusCode&&media is ("application/x-zip-compressed" or "application/zip" or "application/octet-stream");
                if((int)response.StatusCode is >=300 and <400)
                    probes[(o.Row.Id,o.Row.Version)]=(true,"官方重定向（安装时校验）",null);
                else probes[(o.Row.Id,o.Row.Version)]=(zip,zip?"在线可下载":"官方链接当前不可用",zip?response.Content.Headers.ContentLength:null);
            }
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is (HttpRequestException or OperationCanceledException))
            {
                probes[(o.Row.Id,o.Row.Version)]=(true,"离线索引（未验证连接）",null);
            }
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();return Snapshot();
    }

    private static string SafeArchivePath(string dest,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Contains(':')||relative.Contains('\\'))
            throw new InvalidDataException("压缩包内存在不安全路径。");
        var parts=relative.Split('/');if(parts.Any(p=>p.Length==0||p is "." or ".."||p.StartsWith(' ')||p.EndsWith('.')||p.EndsWith(' ')||
            p.Any(c=>c<32||"<>:\"|?*".Contains(c))||
            Regex.IsMatch(p,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\s*\.|\s*$)",RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Unsafe archive entry path: "+relative);
        string p=Path.GetFullPath(Path.Combine(dest,Path.Combine(parts)));
        if(!p.StartsWith(Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Archive path escaped package destination.");
        return p;
    }
    private static async Task Extract(string zip,string dest,IProgress<Stm32SupportPackageProgress>? progress,CancellationToken ct)
    {
        using var fs=File.OpenRead(zip); if(fs.Length>MaxDownload)throw new InvalidDataException("Archive exceeds supported size.");
        using var arc=new ZipArchive(fs,ZipArchiveMode.Read);
        if(arc.Entries.Count==0||arc.Entries.Count>250000)throw new InvalidDataException("压缩包条目数量不正确。");
        var paths=new HashSet<string>(Eq);long total=0;
        foreach(var e in arc.Entries)
        {
            ct.ThrowIfCancellationRequested();string name=e.FullName.TrimEnd('/');
            var p=SafeArchivePath(dest,name);
            if(!paths.Add(p))throw new InvalidDataException("Duplicate archive path: "+name);
            int unix=(e.ExternalAttributes>>16)&0xf000;
            if(unix!=0&&unix!=0x8000&&unix!=0x4000||(e.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Archive contains symbolic link or special device.");
            total=checked(total+e.Length);if(total>MaxExpanded)throw new InvalidDataException("解包大小超过支持上限。");
        }
        long written=0;byte[] buf=new byte[128*1024];
        foreach(var e in arc.Entries)
        {
            ct.ThrowIfCancellationRequested();string path=SafeArchivePath(dest,e.FullName.TrimEnd('/'));
            if(e.FullName.EndsWith('/')){Directory.CreateDirectory(path);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input=e.Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,buf.Length,true);
            long fileBytes=0;
            while(true)
            {
                int count=await input.ReadAsync(buf,ct).ConfigureAwait(false);if(count==0)break;
                fileBytes+=count;written+=count;if(fileBytes>e.Length||written>MaxExpanded)throw new InvalidDataException("Archive entry exceeded declared length.");
                await output.WriteAsync(buf.AsMemory(0,count),ct).ConfigureAwait(false);
            }
            if(fileBytes!=e.Length)throw new InvalidDataException("Archive entry length mismatch.");
            if(written%100<1||fileBytes>1024*1024)progress?.Report(new("正在解包并校验",written,total));
        }
    }
    private static Uri AllowedUrl(string value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||
            uri.Host is not ("sw-center.st.com" or "www.st.com" or "developer.st.com" or "codeload.github.com" or "github.com"))
            throw new InvalidDataException("URL 仅允许 STM32 官方 HTTPS 来源。");
        if((uri.Host is "github.com" or "codeload.github.com")&&!uri.AbsolutePath.StartsWith("/STMicroelectronics/",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub URL 仅允许 STMicroelectronics 官方仓库。");
        return uri;
    }
    private static async Task Download(string source,string path,IProgress<Stm32SupportPackageProgress>? progress,CancellationToken ct)
    {
        Uri url=AllowedUrl(source);
        HttpResponseMessage? response=null;
        try
        {
            for(int n=0;n<6;n++)
            {
                response?.Dispose();
                response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
                if((int)response.StatusCode is >=300 and <400&&response.Headers.Location is {} link)
                {
                    url=AllowedUrl(new Uri(url,link).AbsoluteUri); continue;
                }
                response.EnsureSuccessStatusCode();break;
            }
            if(response==null||!response.IsSuccessStatusCode)throw new InvalidDataException("Too many redirects.");
            long? length=response.Content.Headers.ContentLength;
            if(length>MaxDownload)throw new InvalidDataException("Package download too large.");
            using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true);
            byte[] buffer=new byte[128*1024];long written=0,next=0;
            while(true)
            {
                int count=await input.ReadAsync(buffer,ct).ConfigureAwait(false);if(count==0)break;
                written+=count;if(written>MaxDownload)throw new InvalidDataException("Package download exceeded supported size.");
                await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
                if(written>=next){progress?.Report(new("正在下载官方支持包",written,length));next=written+512*1024;}
            }
            if(length.HasValue&&written!=length.Value)throw new IOException("Incomplete package download.");
        }
        finally{response?.Dispose();}
    }
    private static void RemoveTree(string p)
    {
        if(!Directory.Exists(p))return;
        CheckLinks(p);
        // Never traverse a junction/symlink or delete outside the owned staging folder.
        foreach(var d in Directory.EnumerateDirectories(p)){if(Reparse(d))throw new InvalidDataException("Unexpected link in managed package.");RemoveTree(d);}
        foreach(var f in Directory.EnumerateFiles(p)){if(Reparse(f))throw new InvalidDataException("Unexpected link in managed package.");File.Delete(f);}
        Directory.Delete(p);
    }
    private async Task InstallArchive(string? local,string? url,Offer? expected,IProgress<Stm32SupportPackageProgress>? progress,CancellationToken ct)
    {
        CheckLinks(root);Directory.CreateDirectory(root);
        string staging=Child(root,"stage-"+Guid.NewGuid().ToString("N")), data=Path.Combine(staging,"extract");
        Directory.CreateDirectory(staging);
        try
        {
            ct.ThrowIfCancellationRequested();string zip=Path.Combine(staging,"archive.zip");
            if(local==null)await Download(url!,zip,progress,ct).ConfigureAwait(false);
            else
            {
                // Keep the exact same immutable staged bytes for checksums and extraction.
                using var input=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);
                if(input.Length>MaxDownload)throw new InvalidDataException("支持包超过大小限制。");
                using var copy=new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true);
                await input.CopyToAsync(copy,ct).ConfigureAwait(false);
            }
            string sha,md5;
            using(var fs=File.OpenRead(zip))
            {
                if(fs.Length>MaxDownload)throw new InvalidDataException("Archive exceeds supported size.");
                sha=Convert.ToHexString(await SHA256.HashDataAsync(fs,ct).ConfigureAwait(false));fs.Position=0;
                md5=Convert.ToHexString(await MD5.HashDataAsync(fs,ct).ConfigureAwait(false));
            }
            if(expected?.Md5 is {} digest&&!Eq.Equals(digest,md5))throw new InvalidDataException("官方 MD5 校验不匹配，未安装支持包。");
            Directory.CreateDirectory(data);await Extract(zip,data,progress,ct).ConfigureAwait(false);ct.ThrowIfCancellationRequested();
            bool IsDfp(string dir)=>Directory.EnumerateFiles(dir,"*.pdsc",SearchOption.TopDirectoryOnly).Any(p=>Path.GetFileName(p).Contains("_dfp",StringComparison.OrdinalIgnoreCase));
            bool Identity(string dir)=>File.Exists(Path.Combine(dir,"package.xml"))||IsDfp(dir);
            var roots=new[]{data}.Concat(Directory.EnumerateDirectories(data)).Where(Identity).ToArray();
            if(roots.Length!=1)throw new InvalidDataException("支持包应含一个完整固件或已核验器件包根目录。");
            string found=roots[0];string family,id,version,kind,notes;
            if(IsDfp(found))
            {
                var spec=VerifyDfp(found);(family,id,version,kind)=(spec.Family,spec.Id,spec.Version,"DFP");
                notes="官方器件描述哈希和精确兼容版本均已核验。";
            }
            else
            {
                (family,id,version)=FirmwareInfo(found);kind="Firmware";
                var known=Offers().FirstOrDefault(o=>o.Row.Id==id&&o.Row.Version==version&&Eq.Equals(o.Md5,md5));
                if(url!=null&&known is null)throw new InvalidDataException("在线固件包没有匹配的官方校验值。");
                notes=known is null?"用户选择的本地 SDK；结构和版本已验证，未确认官方校验值。":
                    "官方包 MD5 已匹配，并记录 SHA256；工程生成取决于具体芯片。";
            }
            if(expected!=null&&(expected.Row.Id,expected.Row.Version,expected.Row.Kind)!=(id,version,kind))
                throw new InvalidDataException("下载包与选择的版本或系列不一致。");
            string dest=Location(id,version);CheckLinks(dest);
            if(Directory.Exists(dest)||File.Exists(dest))throw new IOException("该版本已在软件管理的仓库中安装。");
            string install=Path.Combine(staging,"install");Directory.CreateDirectory(install);
            Directory.Move(found,Path.Combine(install,"data"));
            File.WriteAllText(Path.Combine(install,"manifest.json"),JsonSerializer.Serialize(new Receipt(1,family,id,version,kind,url??"Local archive",sha,"data",notes)));
            ct.ThrowIfCancellationRequested();Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Directory.Move(install,dest);
            progress?.Report(new("已安装并校验",1,1));
        }
        finally{RemoveTree(staging);}
    }
    public Task InstallAsync(Stm32SupportPackageVersion row,IProgress<Stm32SupportPackageProgress>? progress=null,CancellationToken cancellationToken=default)
    {
        var offer=Offers().SingleOrDefault(o=>o.Row.Id==row.Id&&o.Row.Version==row.Version&&o.Row.Kind==row.Kind&&o.Row.Available)
            ??throw new InvalidDataException("未识别到官方支持包选项。");
        return Task.Run(()=>InstallArchive(null,offer.Row.Source,offer,progress,cancellationToken),cancellationToken);
    }
    public Task ImportFileAsync(string path,IProgress<Stm32SupportPackageProgress>? progress=null,CancellationToken cancellationToken=default)
    {
        string file=Path.GetFullPath(path);
        if(!File.Exists(file)||Path.GetExtension(file).ToLowerInvariant() is not (".zip" or ".pack"))throw new InvalidDataException("请选择完整 STM32 ZIP 或 DFP .pack 包。");
        return Task.Run(()=>InstallArchive(file,null,null,progress,cancellationToken),cancellationToken);
    }
    public Task ImportUrlAsync(string url,IProgress<Stm32SupportPackageProgress>? progress=null,CancellationToken cancellationToken=default)
    {
        var source=AllowedUrl(url).AbsoluteUri;
        var expected=Offers().SingleOrDefault(o=>o.Row.Source==source);
        return Task.Run(()=>InstallArchive(null,source,expected,progress,cancellationToken),cancellationToken);
    }
    public Task UninstallAsync(string id,string version,CancellationToken cancellationToken=default)=>Task.Run(()=>
    {
        cancellationToken.ThrowIfCancellationRequested();string dir=Location(id,version);CheckLinks(dir);
        if(!Managed(id:id,version:version).Any())throw new InvalidDataException("只能卸载由 SECubemx 自主管理且身份验证通过的包。");
        string trash=Child(root,"removed-"+Guid.NewGuid().ToString("N"));
        // An atomic rename removes it from the active set before cleanup. If cleanup
        // fails, the remaining files stay in the owned quarantine, never elsewhere.
        Directory.Move(dir,trash);RemoveTree(trash);
    },cancellationToken);
}
