using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32Hal2DeviceWindow
{
    private Stm32Hal2PinConfiguration? config;
    private string? projectPath;
    private bool dirty, closingAccepted, saving;
    private readonly Button startEdit=Id(new Button{Content="配置引脚"},"Hal2StartEdit");
    private readonly Button generate=Id(new Button{Content="生成工程"},"Hal2Generate");
    private readonly Button undoEdit=Id(new Button{Content="撤销"},"Hal2Undo");
    private readonly Button saveEdit=Id(new Button{Content="保存工程"},"Hal2Save");
    private readonly Button saveAs=Id(new Button{Content="另存为…"},"Hal2SaveAs");
    private readonly StackPanel exportPanel=new(){Spacing=4,IsVisible=false};
    private readonly TextBox exportPath=Id(new TextBox{Watermark="新工程目录的完整路径（不会覆盖现有目录）",MinWidth=280},"Hal2GeneratePath");
    private readonly TextBlock statusNote=Id(Text(""),"Hal2EditorStatus");
    private readonly StackPanel unsaved=new(){Orientation=Orientation.Horizontal,Spacing=6,IsVisible=false};
    private Action? refreshPins;
    private string WindowTitle=>"SECubemx — "+entry.ReferenceName+(config is null?" · STM32 器件":" · STM32 配置")+(dirty?" *":"");

    public static async Task OpenSavedAsync(Window owner,string path,Stm32Hal2Catalog? catalog=null)
    {
        catalog??=await Task.Run(Stm32Hal2Catalog.Discover)??throw new InvalidDataException("找不到此工程所需的 HAL2 器件资料。");
        var doc=await Task.Run(()=>Stm32Hal2PinConfiguration.Load(catalog,path));
        await new Stm32Hal2DeviceWindow(catalog,doc.Entry,doc,path).ShowDialog(owner);
    }

    private Control EditorToolbar(Stm32Hal2PinConfiguration? opened)
    {
        startEdit.Content=entry.ExecutionEngines.Count>0?"配置引脚（关闭 TrustZone）":"配置引脚";
        startEdit.Click+=(_,_)=>{
            if(config is not null||code is null)return;
            try
            {
                config=Stm32Hal2PinConfiguration.Create(catalog,entry,code,"NoTZ");
                statusNote.Text="已按 "+code+" 打开引脚配置。单击芯片焊盘选择 GPIO 或复用功能。";
                UpdateToolbar();refreshPins?.Invoke();
            }
            catch(Exception ex){statusNote.Text="该订货号或上下文暂不可配置："+ex.Message;}
        };
        undoEdit.Click+=(_,_)=>Change(()=>config!.Undo(),"已撤销上一步。");
        saveEdit.Click+=async(_,_)=>await SaveAsync();saveAs.Click+=async(_,_)=>await SaveAsync(true);
        generate.Click+=(_,_)=>{
            if(exportPath.Text is not {Length:>0}&&projectPath!=null)exportPath.Text=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!,config!.OrderCode+"-CMake");
            exportPanel.IsVisible=true;exportPath.Focus();
        };
        if(opened!=null){orderCodes.SelectedItem=opened.OrderCode;code=opened.OrderCode;statusNote.Text="已读取工程："+projectPath;}
        var bar=new WrapPanel();
        foreach(var c in new Control[]{Text("订货号"),orderCodes,startEdit,undoEdit,saveEdit,saveAs,generate})
        {c.Margin=new Thickness(0,0,8,3);bar.Children.Add(c);}
        return bar;
    }
    private void UpdateToolbar()
    {
        orderCodes.IsEnabled=config is null;
        startEdit.IsVisible=config is null;
        startEdit.IsEnabled=config is null&&code is not null;
        undoEdit.IsEnabled=config?.CanUndo==true&&!saving;
        saveEdit.IsEnabled=saveAs.IsEnabled=config!=null&&!saving;
        var supported=config is not null&&Stm32Hal2ProjectGenerator.IsSupported(entry.Ppn,config.OrderCode,config.Context);
        generate.IsEnabled=supported&&!saving&&config!.Routes.Count>0&&config.Routes.All(r=>r.Signal=="GPIO"&&config.GetGpio(r.Position)!=null);
        ToolTip.SetTip(generate,!supported?"当前具体订货号或上下文尚未验证工程生成。":!generate.IsEnabled?"请先分配至少一个 GPIO 并填写每个引脚的电气属性；已分配的 AF 暂不能生成。":"从当前引脚配置直接生成含设备支持文件的 CMake 工程。");
        Title=WindowTitle;
    }

    private Control Footer()
    {
        var close=Id(new Button{Content="返回"},"Hal2Close");close.Click+=(_,_)=>Close();
        var discard=Id(new Button{Content="放弃修改并关闭"},"Hal2DiscardClose");
        discard.Click+=(_,_)=>{closingAccepted=true;Close();};
        var keep=new Button{Content="继续编辑"};keep.Click+=(_,_)=>unsaved.IsVisible=false;
        unsaved.Children.Add(Text("有未保存的修改。"));unsaved.Children.Add(discard);unsaved.Children.Add(keep);
        Closing+=(_,args)=>{if(dirty&&!closingAccepted){args.Cancel=true;unsaved.IsVisible=true;}};
        var controls=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,Children={unsaved,close}};
        var grid=new Grid{ColumnDefinitions=new("*,Auto")};
        grid.Children.Add(statusNote);Grid.SetColumn(controls,1);grid.Children.Add(controls);
        var browse=new Button{Content="选择父目录…"};
        browse.Click+=async(_,_)=>{
            try{var dirs=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择 CMake 工程的上级目录"});
              if(dirs.FirstOrDefault()?.TryGetLocalPath() is {} parent)exportPath.Text=Path.Combine(parent,config!.OrderCode+"-CMake");}
            catch(Exception ex){statusNote.Text="无法选择目录："+ex.Message;}
        };
        var submit=Id(new Button{Content="生成到此目录"},"Hal2GenerateSubmit");
        submit.Click+=async(_,_)=>await GenerateAsync();
        var cancel=new Button{Content="取消"};cancel.Click+=(_,_)=>exportPanel.IsVisible=false;
        var row=new Grid{ColumnDefinitions=new("*,Auto,Auto,Auto"),ColumnSpacing=5};
        foreach(var (ctl,col) in new (Control,int)[]{(exportPath,0),(browse,1),(submit,2),(cancel,3)}){Grid.SetColumn(ctl,col);row.Children.Add(ctl);}
        exportPanel.Children.Add(Text("将当前 GPIO 配置生成为新的 CMake 工程。目标目录须尚不存在。"));
        exportPanel.Children.Add(row);return new StackPanel{Spacing=5,Children={exportPanel,grid}};
    }

    private async Task GenerateAsync()
    {
        if(config is null||!generate.IsEnabled)return;
        saving=true;UpdateToolbar();
        try
        {
            string? target=exportPath.Text?.Trim();
            if(string.IsNullOrWhiteSpace(target)||!Path.IsPathFullyQualified(target))throw new InvalidDataException("请填写完整的新工程目录路径。");
            exportPanel.IsEnabled=false;
            await Task.Run(()=>Stm32Hal2ProjectGenerator.Generate(config,target));exportPanel.IsVisible=false;statusNote.Text="工程已生成："+target;
        }
        catch(Exception ex){statusNote.Text="未能生成工程："+ex.Message;}
        finally{exportPanel.IsEnabled=true;saving=false;UpdateToolbar();}
    }
    private async Task SaveAsync(bool saveAsCopy=false)
    {
        if(config is null||saving)return;saving=true;UpdateToolbar();
        try
        {
            string? path=!saveAsCopy&&projectPath?.EndsWith(".stmx",StringComparison.OrdinalIgnoreCase)==true?projectPath:null;
            if(path is null)
            {
                path=await new Stm32SaveFormatDialog(config.OrderCode,projectPath,Stm32SaveFormatDialog.NewDeviceReason).ShowDialog<string?>(this);
            }
            if(path is null)return;
            config.Save(path);projectPath=path;dirty=false;unsaved.IsVisible=false;statusNote.Text="工程已保存："+path;
        }
        catch(Exception ex){statusNote.Text="保存失败，修改仍在当前窗口："+ex.Message;}
        finally{saving=false;UpdateToolbar();}
    }
    private void Change(Func<bool> mutate,string success)
    {
        if(config is null||saving)return;
        try
        {
            if(!mutate())return;dirty=true;statusNote.Text=success+" 已分配 "+config.Routes.Count+" 个引脚。";
            UpdateToolbar();refreshPins?.Invoke();
        }
        catch(Exception ex){statusNote.Text="修改未应用："+ex.Message;}
    }
    private IReadOnlyDictionary<string,string> PinMap()=>config?.Routes.ToDictionary(r=>r.DiePad,r=>r.Signal,StringComparer.OrdinalIgnoreCase)
        ??new Dictionary<string,string>();
    private static string RouteText(Stm32Hal2Route r)=>r.DiePad+" · "+(r.Signal=="GPIO"?"通用输入/输出（GPIO）":Stm32ChineseUi.WithToken(Stm32ChineseUi.Signal(r.Signal),r.Signal))
        +(r.Alternate is {} af?" · AF"+af:"");
    private void RenderPinEditor(StackPanel panel,string position)
    {
        if(config is null){panel.Children.Add(Text("浏览模式。要配置此引脚，请选择精确订货号并点击“配置引脚”。"));return;}
        var current=config.Routes.FirstOrDefault(r=>r.Position==position);
        panel.Children.Add(Id(Text(current is null?"当前：未分配":"当前："+RouteText(current),true),"Hal2CurrentRoute"));
        IReadOnlyList<Stm32Hal2Route> candidates;
        try{candidates=config.Candidates(position);}catch(Exception ex){panel.Children.Add(Text("此焊盘不能编辑："+ex.Message));return;}
        if(candidates.Count>0)
        {
            var options=Id(new ComboBox{ItemsSource=candidates,SelectedItem=current,PlaceholderText="选择引脚功能",
                HorizontalAlignment=HorizontalAlignment.Stretch,ItemTemplate=new FuncDataTemplate<Stm32Hal2Route>((r,_)=>Text(r is null?"":RouteText(r)))},"Hal2RouteOptions");
            panel.Children.Add(options);
            var assign=Id(new Button{Content="应用引脚功能",IsEnabled=false},"Hal2ApplyRoute");
            options.SelectionChanged+=(_,_)=>assign.IsEnabled=options.SelectedItem is Stm32Hal2Route r&&r!=current;
            assign.Click+=(_,_)=>{if(options.SelectedItem is Stm32Hal2Route r)Change(()=>{config.Assign(r);return true;},RouteText(r));};
            panel.Children.Add(assign);
        }
        else panel.Children.Add(Text("此焊盘没有已验证可分配的功能（可能为电源、调试、共享或受限制的引脚）。"));
        if(current!=null)
        {
            if(current.Signal=="GPIO"&&config.SupportsGpioSettings(position))RenderGpioEditor(panel,position);
            var clear=Id(new Button{Content="取消该脚分配"},"Hal2RemoveRoute");
            clear.Click+=(_,_)=>Change(()=>config.Remove(position),"已取消分配。");panel.Children.Add(clear);
        }
    }
}