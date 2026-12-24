using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckNativeGenerationUi(Stm32OfficialDatabase db,string output)
    {
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        if(type.GetField("engine",f)?.FieldType!=typeof(Stm32NativeEngine))throw new InvalidOperationException("Native engine required");
        var engine=new Stm32NativeEngine(db);
        var source=Stm32OfficialProjectStore.Create(db.Entries.First(x=>x.ReferenceName=="STM32F407VGTx"));
        source.Name="PreviewGenSafety";source.LibraryCopyMode="copy as reference";
        var accepted=engine.Confirm(source,[new(Stm32OfficialActionKind.Pin,"PB0","GPIO_Output")]);
        Check(accepted.Succeeded,"native source fixture confirmed");
        string original=Path.Combine(output,"original-editor.stmx");Stm32OfficialProjectStore.Save(accepted.Project!,original);
        string target=Path.Combine(output,"generated");Directory.CreateDirectory(target);
        string unrelated=Path.Combine(target,"AAA-user-unrelated.stmx");
        File.WriteAllText(unrelated,"Unmanaged user document; never modify.");
        string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        string otherHash=Hash(unrelated),originalHash=Hash(original);
        var window=(Window)Activator.CreateInstance(type,db,original)!;currentWindow=window;window.Show();
        try
        {
            Wait(()=>type.GetProperty("IsVerified",f)?.GetValue(window)is true,"native source opened");
            var generate=type.GetMethod("GenerateToDirectoryAsync",f)??throw new MissingMethodException();
            bool Generate()
            {
                var task=(Task<bool>)generate.Invoke(window,[target,false])!;
                Wait(()=>task.IsCompleted,"real generation transaction",TimeSpan.FromSeconds(45));
                return task.GetAwaiter().GetResult();
            }
            Check(Generate(),"actual toolbar execution path generates to populated folder");
            string own=Path.Combine(target,"PreviewGenSafety.stmx");
            Check(File.Exists(own)&&File.Exists(Path.Combine(target,".secubemx-native","manifest.json")),"generator owns exactly its planned snapshot and manifest");
            Check(Hash(unrelated)==otherHash,"unrelated user stmx byte-for-byte unchanged");
            Check(Hash(original)==originalHash&&Equals(type.GetField("projectFile",f)?.GetValue(window),original),"original source and editor save path remain separate");
            string generatedHash=Hash(own);
            Check(Generate(),"repeat generation accepted, manifest not spoiled by external Save");
            Check(Hash(unrelated)==otherHash&&Hash(original)==originalHash&&Hash(own)==generatedHash,"repeat generation preserves unrelated/original/managed bytes");
            var opened=(Window)Activator.CreateInstance(type,db,own)!;currentWindow=opened;opened.Show();
            try
            {
                Wait(()=>type.GetProperty("IsVerified",f)?.GetValue(opened)is true,"generated snapshot opened");
                Check(type.GetField("projectFile",f)?.GetValue(opened)is null&&Equals(type.GetField("previewOriginalFile",f)?.GetValue(opened),own),"opened generated snapshot requires Save As, no manifest overwrite");
            }
            finally{type.GetField("dirty",f)?.SetValue(opened,false);opened.Close();Pump();}
        }
        finally{type.GetField("dirty",f)?.SetValue(window,false);window.Close();Pump();}
    }
}
