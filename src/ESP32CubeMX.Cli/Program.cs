using ESP32CubeMX.Core;

try
{
    if (args.Length == 1 && args[0] == "chips")
    {
        foreach(var chip in ChipCatalog.All) Console.WriteLine($"{chip.Target}\t{chip.Name}\t{chip.Pins.Count} GPIO\t{chip.Description}");
        return 0;
    }
    if(args.Length<2){Console.WriteLine("ESP32CubeMX CLI\nchips | validate <project.espmx> | generate <project.espmx> <directory> | build <project.espmx> <directory> | pinout <project.espmx> <csv>");return 2;}
    var project=ProjectStore.Load(args[1]);
    var diagnostics=ConfigValidator.Validate(project);
    foreach(var diagnostic in diagnostics)Console.WriteLine($"{diagnostic.Severity}: {diagnostic.Message}");
    if(diagnostics.Any(d=>d.Severity=="错误"))return 1;
    switch(args[0])
    {
        case "validate": return 0;
        case "generate" when args.Length==3: ProjectGenerator.Generate(project,args[2]);return 0;
        case "build" when args.Length==3:
            ProjectGenerator.Generate(project,args[2]);
            return await SdkRunner.RunAsync(project.SdkPath,args[2],["build"],Console.WriteLine);
        case "pinout" when args.Length==3:
            string Csv(string text)=>"\""+text.Replace("\"","\"\"")+"\"";
            File.WriteAllLines(args[2],new[]{"GPIO,Function,Label,Locked"}.Concat(project.Pins.OrderBy(p=>p.Pin).Select(p=>$"{p.Pin},{Csv(p.Function)},{Csv(p.Label)},{p.Locked}")));return 0;
        default: Console.Error.WriteLine("命令或参数无效。");return 2;
    }
}
catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
