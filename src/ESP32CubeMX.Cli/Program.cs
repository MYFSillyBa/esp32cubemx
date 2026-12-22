using ESP32CubeMX.Core;

try
{
    if (args.Length == 1 && args[0] == "chips")
    {
        foreach(var chip in ChipCatalog.All) Console.WriteLine($"{chip.Target}\t{chip.Name}\t{chip.Pins.Count} GPIO\t{chip.Description}");
        return 0;
    }
    if(args.Length<2){Console.WriteLine("ESP32CubeMX CLI\nchips | validate <project.espmx> | generate <project.espmx> <directory> | pinout <project.espmx> <csv> | build <directory> | static-check <directory> <cppcheck|clang-tidy> [executable] | simulate <project.espmx> | native-sim <project.espmx> <compiler> <staging> | datasheet-import <file> <part> [cache]");return 2;}
    if(args[0]=="datasheet-import"&&args.Length is 3 or 4)
    {
        var result=DatasheetLibrary.Import(args[1],args[2],args.Length==4?args[3]:null);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));return 0;
    }
    if(args[0]=="simulate"&&args.Length==2)
    {
        var result=FirmwareSimulation.Run(ProjectStore.Load(args[1]));Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));return result.Passed?0:1;
    }
    if(args[0]=="native-sim"&&args.Length==4)
    {
        var result=await NativeFirmwareSimulation.RunAsync(ProjectStore.Load(args[1]),args[2],args[3],Console.WriteLine);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));return result.Passed?0:1;
    }
    if(args[0]=="build"&&args.Length==2)
    {
        var report=await FirmwareVerification.BuildAsync(args[1],Console.WriteLine);
        Console.WriteLine(report.Succeeded?"Build succeeded. "+report.Artifact:"Build failed. "+report.LogPath);
        return report.Succeeded?0:1;
    }
    if(args[0]=="static-check"&&args.Length is 3 or 4)
    {
        var report=await FirmwareVerification.AnalyzeAsync(args[1],args[2],args.Length==4?args[3]:null,Console.WriteLine);
        foreach(var diagnostic in report.Diagnostics)Console.WriteLine($"{diagnostic.Severity}: {diagnostic.File}:{diagnostic.Line} {diagnostic.Message}");
        Console.WriteLine(report.Message);return report.Completed?(report.ExitCode==0?0:1):2;
    }
    var project=ProjectStore.Load(args[1]);
    var diagnostics=ConfigValidator.Validate(project);
    foreach(var diagnostic in diagnostics)Console.WriteLine($"{diagnostic.Severity}: {diagnostic.Message}");
    if(diagnostics.Any(d=>d.Severity=="错误"))return 1;
    switch(args[0])
    {
        case "validate": return 0;
        case "generate" when args.Length==3: ProjectGenerator.Generate(project,args[2]);return 0;
        case "pinout" when args.Length==3:
            string Csv(string text)=>"\""+text.Replace("\"","\"\"")+"\"";
            File.WriteAllLines(args[2],new[]{"GPIO,Function,Label,Locked"}.Concat(project.Pins.OrderBy(p=>p.Pin).Select(p=>$"{p.Pin},{Csv(p.Function)},{Csv(p.Label)},{p.Locked}")));return 0;
        default: Console.Error.WriteLine("命令或参数无效。");return 2;
    }
}
catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
