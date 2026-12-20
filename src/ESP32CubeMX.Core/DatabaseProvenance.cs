namespace ESP32CubeMX.Core;

public sealed record DatabaseSource(string Name,string Revision,string Url,string Sha256="");

public static class DatabaseProvenance
{
    public static IReadOnlyList<DatabaseSource> Describe(ProjectConfig project)
    {
        var soc=HardwareDatabase.Get(project.Target);
        var package=PackageCatalog.ForProject(project);
        var result=new List<DatabaseSource>{new("封装及型号",package.Source.Length>0?package.Source:"当前封装资料",package.Documentation.Length>0?package.Documentation:ChipCatalog.Get(project.Target).Documentation)};
        foreach(var file in soc.Hashes.OrderBy(p=>p.Key))
        {
            string folder=file.Key=="io_mux_reg.h"?"register/soc":"include/soc";
            result.Add(new(file.Key,soc.Source,$"https://github.com/espressif/esp-idf/blob/{soc.Source}/components/soc/{project.Target}/{folder}/{file.Key}",file.Value));
        }
        return result;
    }
}
