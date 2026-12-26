using System.Collections.ObjectModel;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

// HAL2 is a distinct catalog, not an extension of the HAL1 XML engine.
// Official descriptor and execution-context identities are preserved, even
// while the new provider deliberately exposes read-only data.
public sealed record Stm32Hal2ExecutionEngine(string Name,string TrustZone,string Security,bool IsDefault);
public sealed record Stm32Hal2Descriptor(string Kind,string RelativePath,string SchemaVersion,string Version,
    string ActualSchemaVersion,string ActualVersion,bool Available,string? Diagnostic);
public sealed record Stm32Hal2DeviceEntry(string Id,string ReferenceName,string Family,string Line,string Package,
    string DieName,string PackName,string PackVersion,IReadOnlyList<string> OrderCodes,
    IReadOnlyList<Stm32Hal2ExecutionEngine> ExecutionEngines,IReadOnlyDictionary<string,Stm32Hal2Descriptor> Descriptors)
{
    public string Ppn=>ReferenceName;
    public bool Complete=>new[]{"pinout","clock","peripherals","DMA","NVIC","EXTI"}
        .All(k=>Descriptors.TryGetValue(k,out var d)&&d.Available);
}
public sealed partial class Stm32Hal2Catalog
{
    private static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> SupportedPacks=new(Eq)
        {"stm32c5xx_dfp","stm32g5xx_dfp","stm32h7pxx_dfp"};
    private static readonly string[] Required=["pinout","clock","peripherals","DMA","EXTI","NVIC"];
    private const long MaxDescriptorBytes=32L*1024*1024;
    private readonly Dictionary<string,Stm32Hal2DeviceEntry> byId=new(Eq);
    private readonly Dictionary<string,string> roots=new(Eq);
    public IReadOnlyList<Stm32Hal2DeviceEntry> Entries{get;}
    public IReadOnlyList<string> Diagnostics{get;}
    public string Root{get;}

    private Stm32Hal2Catalog(string root,IReadOnlyList<Stm32Hal2DeviceEntry> entries,
        Dictionary<string,string> packRoots,IReadOnlyList<string> diagnostics)
    {
        Root=root;Entries=entries;Diagnostics=diagnostics;
        foreach(var e in entries){if(!byId.TryAdd(e.Id,e))throw new InvalidDataException("Duplicate HAL2 device identity "+e.Id);}
        foreach(var p in packRoots)roots.Add(p.Key,p.Value);
    }

    public static Stm32Hal2Catalog? Discover()
    {
        // The explicit development-data override is still honored. Normal users
        // get the embedded catalog plus their software-managed, verified packs.
        var configured=Environment.GetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH");
        if(!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
        {
            try {return Open(configured);} catch(Exception ex) when(IsUnreadableSource(ex)) { }
        }
        return OpenInstalled(Path.Combine(AppContext.BaseDirectory,"data","stm32-hal2"),
            Stm32SupportPackageManager.GetManagedRoots("DFP"), Stm32SupportPackageManager.GetExternalRoots("DFP"));
    }

    public static Stm32Hal2Catalog Open(string root)
    {
        var full=Path.GetFullPath(root);
        if(!Directory.Exists(full))throw new DirectoryNotFoundException(full);
        var files=Directory.EnumerateFiles(full,"*.pdsc",SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateDirectories(full).Where(d=>!Reparse(d))
                .SelectMany(d=>Directory.EnumerateFiles(d,"*.pdsc",SearchOption.TopDirectoryOnly))).Order(Eq).ToArray();
        var entries=new List<Stm32Hal2DeviceEntry>();var roots=new Dictionary<string,string>(Eq);
        var diagnostics=new List<string>();
        foreach(var file in files)
        {
            if(Reparse(file))continue;
            var pack=ReadPack(file,diagnostics);
            if(pack is null)continue;
            if(!roots.TryAdd(pack.Value.Name,Path.GetDirectoryName(file)!))
                throw new InvalidDataException("Ambiguous duplicate HAL2 device pack: "+pack.Value.Name);
            entries.AddRange(pack.Value.Entries);
        }
        if(entries.Count==0)throw new InvalidDataException("No real STM32 HAL2 device descriptors found.");
        return new(full,entries.OrderBy(x=>x.Family,Eq).ThenBy(x=>x.ReferenceName,Eq).ToArray(),roots,diagnostics.AsReadOnly());
    }

    private static bool Reparse(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    private static string Attr(XElement e,string name)=>(string?)e.Attribute(name)??"";
    private static IEnumerable<XElement> Elements(XContainer x,string name)=>x.Elements().Where(e=>e.Name.LocalName==name);
    private static XElement? Element(XContainer x,string name)=>Elements(x,name).FirstOrDefault();
    private static string Field(XContainer x,string name)=>Element(x,name)?.Value.Trim()??"";
    private static string Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    private static XDocument ReadXml(string file)
    {
        using var reader=XmlReader.Create(file,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxDescriptorBytes});
        return XDocument.Load(reader,LoadOptions.None);
    }
    private static JsonDocument ReadJson(string file)
    {
        if(new FileInfo(file).Length>MaxDescriptorBytes)throw new InvalidDataException("HAL2 descriptor exceeds supported size.");
        using var stream=File.OpenRead(file);
        return JsonDocument.Parse(stream,new JsonDocumentOptions{MaxDepth=128});
    }
    private static string? SafePath(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Contains(':'))return null;
        var parts=relative.Replace('\\','/').Split('/');
        if(parts.Length<2||!Eq.Equals(parts[0],"Descriptors")||parts.Any(p=>p is "" or "." or ".."))return null;
        string path=Path.GetFullPath(Path.Combine(root,Path.Combine(parts)));
        string prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
        if(!File.Exists(path))return null;
        string step=root;
        foreach(var part in parts){step=Path.Combine(step,part);if(Reparse(step))return null;}
        return path;
    }

    private sealed record Spec(string Kind,string Path,string Schema,string Version);
    private sealed record RawInfo(string Schema,string Version,string Master,string Package,string Die);
    private static RawInfo Inspect(string path)
    {
        using var document=ReadJson(path);var json=document.RootElement;
        if(json.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("HAL2 descriptor root is not an object.");
        string package="",die="";
        if(json.TryGetProperty("characteristics",out var c)){package=Text(c,"package_name");die=Text(c,"die_name");}
        return new(Text(json,"schema_version"),Text(json,"version"),Text(json,"master_clock_version"),package,die);
    }

    private static XElement? Cube(XElement source)
    {
        var env=Elements(source,"environment").FirstOrDefault(e=>Attr(e,"name")=="STM32Cube");
        return env is null?null:Element(env,"device");
    }
    private static IReadOnlyList<Stm32Hal2ExecutionEngine> Engines(XElement cube)
    {
        var container=Element(cube,"execution-engines");
        if(container is null)return [];
        return container.Descendants().Where(e=>e.Name.LocalName=="engine")
            .Select(e=>new Stm32Hal2ExecutionEngine(Attr(e,"name"),Attr(e,"TZEN"),Attr(e,"Dsecure"),Eq.Equals(Attr(e,"default"),"true")))
            .Where(e=>e.Name.Length>0).Distinct().ToArray();
    }

    private sealed class Item
    {
        public required string Ppn,Family,Line,Package,Die;
        public required IReadOnlyList<Stm32Hal2ExecutionEngine> Engines;
        public required Dictionary<string,Stm32Hal2Descriptor> Descriptors;
        public List<string> Orders {get;}=[];
        public string Signature=>string.Join("|",Family,Line,Package,Die,
            string.Join(";",Descriptors.Values.OrderBy(d=>d.Kind,Eq).Select(d=>string.Join(":",d.Kind,d.RelativePath,d.SchemaVersion,d.Version))),
            string.Join(";",Engines.Select(e=>string.Join(":",e.Name,e.TrustZone,e.Security,e.IsDefault))));
    }
    private static (string Name,IReadOnlyList<Stm32Hal2DeviceEntry> Entries)? ReadPack(string pdsc,List<string> diagnostics)
    {
        var document=ReadXml(pdsc);var p=document.Root??throw new InvalidDataException("Missing DFP root.");
        string name=Field(p,"name"),vendor=Field(p,"vendor");
        if(!SupportedPacks.Contains(name)||!Eq.Equals(vendor,"STMicroelectronics"))return null;
        string version=Attr(Element(Element(p,"releases")??throw new InvalidDataException("No DFP releases."),"release")
            ??throw new InvalidDataException("No DFP release."),"version");
        if(version.Length==0)throw new InvalidDataException("Versionless DFP "+name);
        var packRoot=Path.GetDirectoryName(pdsc)!;
        var rawCache=new Dictionary<string,RawInfo?>(Eq);
        var rawError=new Dictionary<string,string>(Eq);
        var warnings=new HashSet<string>(StringComparer.Ordinal);
        RawInfo? Info(string relative)
        {
            if(rawCache.TryGetValue(relative,out var value))return value;
            string? file=SafePath(packRoot,relative);
            if(file is null){rawError[relative]="descriptor missing or unsafe path";return rawCache[relative]=null;}
            try{return rawCache[relative]=Inspect(file);}
            catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException)
            {rawError[relative]="invalid descriptor: "+ex.GetType().Name;return rawCache[relative]=null;}
        }
        Stm32Hal2Descriptor Descriptor(Spec spec)
        {
            var raw=Info(spec.Path);
            if(raw is null)return new(spec.Kind,spec.Path,spec.Schema,spec.Version,"","",false,rawError.GetValueOrDefault(spec.Path));
            string? warning=null;bool available=true;
            if(!Eq.Equals(spec.Version,raw.Version))
            {warning="DFP data version mismatch";available=false;}
            else if(Eq.Equals(spec.Kind,"clock"))
            {
                // master_clock_version describes a different layer from the PDSC schema version.
                if(raw.Master.Length==0){warning="clock master version missing";available=false;}
            }
            else if(!Eq.Equals(spec.Schema,raw.Schema))
            {
                // Two explicitly witnessed upstream discrepancies in the C5 2.2.0 metadata.
                // Parsers use the actual schema, and no mismatched data version is accepted.
                bool observed=Eq.Equals(name,"stm32c5xx_dfp")&&version=="2.2.0"&&
                    ((Eq.Equals(spec.Kind,"peripherals")&&spec.Schema=="1.11.0"&&raw.Schema=="1.12.0")||
                     (Eq.Equals(spec.Kind,"EXTI")&&spec.Schema=="1.2.0"&&raw.Schema=="1.2.1"));
                warning=observed?"Known upstream C5 schema declaration discrepancy (actual schema used)":"Unrecognized descriptor schema mismatch";
                available=observed;
            }
            if(warning is not null)warnings.Add($"{name}/{spec.Path}: {warning} ({spec.Schema} / {raw.Schema})");
            return new(spec.Kind,spec.Path,spec.Schema,spec.Version,raw.Schema,raw.Version,available,warning);
        }

        var byPpn=new Dictionary<string,Item>(Eq);
        foreach(var device in p.Descendants().Where(e=>e.Name.LocalName=="device"&&Attr(e,"Dname").Length>0))
        {
            var variants=Elements(device,"variant").Where(v=>Attr(v,"Dvariant").Length>0).ToArray();
            var leaves=variants.Length>0?variants:[device];
            foreach(var leaf in leaves)
            {
                var order=Attr(leaf,leaf==device?"Dname":"Dvariant");
                var specs=new Dictionary<string,Spec>(Eq);
                string family="",line="",ppn="";
                IReadOnlyList<Stm32Hal2ExecutionEngine> engines=[];
                foreach(var parent in leaf.AncestorsAndSelf().Reverse())
                {
                    if(Attr(parent,"Dfamily") is {Length:>0} f)family=f;
                    if(Attr(parent,"DsubFamily") is {Length:>0} l)line=l;
                    var cube=Cube(parent);if(cube is null)continue;
                    if(Element(cube,"extra-attributes") is {} attributes)
                    {
                        var field=Elements(attributes,"extra-attribute").FirstOrDefault(a=>Eq.Equals(Attr(a,"name"),"PPN"));
                        if(field is not null&&Attr(field,"value") is {Length:>0} value)ppn=value;
                    }
                    if(Element(cube,"execution-engines") is not null)engines=Engines(cube);
                    if(Element(cube,"descriptors") is {} refs)
                    foreach(var node in Elements(refs,"descriptor"))
                    {
                        string kind=Attr(node,"schemaType"),path=Attr(node,"path"),schema=Attr(node,"schemaVersion"),v=Attr(node,"version");
                        if(kind.Length==0||path.Length==0||schema.Length==0||v.Length==0)
                            throw new InvalidDataException($"Incomplete descriptor identity: {name}/{order}");
                        // CMSIS pack hierarchy: closer definitions replace inherited ones.
                        specs[kind]=new(kind,path,schema,v);
                    }
                }
                if(ppn.Length==0||!specs.TryGetValue("pinout",out var pin))
                {diagnostics.Add($"{name}/{order}: no official PPN or pinout identity; not added");continue;}
                var pinDescriptor=Descriptor(pin);
                var pinInfo=Info(pin.Path);
                if(!pinDescriptor.Available||pinInfo is null||pinInfo.Package.Length==0||pinInfo.Die.Length==0)
                {diagnostics.Add($"{name}/{order}: real package or die descriptor unavailable; not added");continue;}
                var refsByKind=specs.Values.ToDictionary(s=>s.Kind,Descriptor,Eq);
                var item=new Item{Ppn=ppn,Family=family,Line=line,Package=pinInfo.Package,Die=pinInfo.Die,Engines=engines,Descriptors=refsByKind};
                if(byPpn.TryGetValue(ppn,out var prior))
                {
                    if(prior.Signature!=item.Signature)
                        throw new InvalidDataException($"Conflicting descriptor/context identities for {name}/{ppn}");
                    prior.Orders.Add(order);
                }
                else{byPpn.Add(ppn,item);item.Orders.Add(order);}
            }
        }
        diagnostics.AddRange(warnings.Order(StringComparer.Ordinal));
        var entries=byPpn.Values.Select(i=>new Stm32Hal2DeviceEntry(
            $"hal2:{name}@{version}:{i.Ppn}",i.Ppn,i.Family,i.Line,i.Package,i.Die,name,version,
            i.Orders.Distinct(Eq).Order(Eq).ToArray(),i.Engines,
            new ReadOnlyDictionary<string,Stm32Hal2Descriptor>(i.Descriptors))).ToArray();
        foreach(var item in entries)
        {
            var missing=Required.Where(k=>!item.Descriptors.TryGetValue(k,out var d)||!d.Available).ToArray();
            if(missing.Length!=0)diagnostics.Add($"{item.ReferenceName}: unavailable "+string.Join(", ",missing));
        }
        return(name,entries);
    }

    public string? ResolveDescriptor(Stm32Hal2DeviceEntry entry,string kind)
    {
        if(owners.TryGetValue(entry.Id,out var owner))return owner.ResolveDescriptor(entry,kind);
        if(!byId.TryGetValue(entry.Id,out var actual)||!actual.Descriptors.TryGetValue(kind,out var d)||!d.Available)return null;
        return roots.TryGetValue(actual.PackName,out var pack)?SafePath(pack,d.RelativePath):null;
    }
    public JsonDocument ReadDescriptor(Stm32Hal2DeviceEntry entry,string kind)
    {
        string path=ResolveDescriptor(entry,kind)??throw new InvalidDataException($"HAL2 descriptor unavailable: {entry.ReferenceName}/{kind}");
        return ReadJson(path); // caller owns the document; no unbounded graph cache
    }
}
