using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ESP32CubeMX.Desktop;

/// <summary>The process, native HWNDs and installed shortcuts represent the same Shell app, across releases.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsShellBrand
{
    internal const string AppId = "MYFSillyBa.SECubemx.NativePreview";
    private const string Name = "SECubemx Native Preview", Legacy = "SECubemx Native Preview Legacy";
    private static readonly Guid AppModel = new("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3");
    private static readonly Guid ShellClass = new("00021401-0000-0000-c000-000000000046");
    private static readonly Guid StoreId = typeof(IStore).GUID;
    private static readonly Dictionary<int, IntPtr> Icons = new();
    private static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("Missing process path.");
    private static string IconFile => Path.Combine(AppContext.BaseDirectory, "SECubemx-shell.ico");
    private static string VersionIcon => Path.Combine(AppContext.BaseDirectory, $"ESP32CubeMX-{typeof(WindowsShellBrand).Assembly.GetName().Version!.ToString(3)}.ico");

    internal static void Initialize()
    {
        _ = SetCurrentProcessExplicitAppUserModelID(AppId);
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!window.ShowInTaskbar || window.TryGetPlatformHandle() is not { Handle: var hwnd, HandleDescriptor: "HWND" } || hwnd == IntPtr.Zero) return;
            try
            {
                // Set native small/large HICONs; PNG remains the cross-platform title-bar fallback.
                var icon = File.Exists(VersionIcon) ? VersionIcon : IconFile;
                if (File.Exists(icon))
                {
                    uint dpi = GetDpiForWindow(hwnd); if (dpi == 0) dpi = 96;
                    for (int kind = 0; kind <= 1; kind++)
                    {
                        int size = Math.Max(1, GetSystemMetricsForDpi(kind == 0 ? 49 : 11, dpi));
                        if (!Icons.TryGetValue(size, out var hicon) || hicon == IntPtr.Zero)
                            Icons[size] = hicon = LoadImageW(IntPtr.Zero, icon, 1, size, size, 0x10);
                        if (hicon != IntPtr.Zero) SendMessageW(hwnd, 0x80, kind, hicon);
                    }
                }
                Guid iid = StoreId;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) >= 0)
                {
                    try
                    {
                        Put(store, 2, "\"" + Exe + "\"");
                        Put(store, 4, Name); // invariant product name, paired with RelaunchCommand
                        Put(store, 3, (File.Exists(icon) ? icon : Exe) + ",0");
                        Put(store, 5, AppId);
                        store.Commit();
                    }
                    finally { Marshal.FinalReleaseComObject(store); }
                }
            }
            catch (Exception error) when (error is COMException or EntryPointNotFoundException or IOException)
            { System.Diagnostics.Trace.WriteLine(error); }
        });
    }

    // Only the installer invokes this headless mode. No pin-list/cache modifications.
    internal static int Maintain(string desktop, string programs, string mode)
    {
        if (mode is not ("install-desktop" or "install-no-desktop" or "uninstall")) return 2;
        try
        {
            if (!Path.IsPathFullyQualified(desktop) || !Path.IsPathFullyQualified(programs)) return 2;
            bool install = mode != "uninstall";
            var menuDirectory = Path.Combine(programs, Name);
            var oldDirectory = Path.Combine(programs, Legacy);
            var menu = Path.Combine(menuDirectory, Name + ".lnk");
            var oldMenu = Path.Combine(oldDirectory, Legacy + ".lnk");
            var current = Path.Combine(desktop, Name + ".lnk");
            var oldDesktop = Path.Combine(desktop, Legacy + ".lnk");
            if (install)
            {
                if (!File.Exists(VersionIcon) && !File.Exists(IconFile)) return 3;
                Directory.CreateDirectory(menuDirectory);
                Ensure(menu); RemoveOwned(oldMenu);
                if (mode == "install-desktop") { Directory.CreateDirectory(desktop); Ensure(current); }
                else RemoveOwned(current);
                RemoveOwned(oldDesktop);
            }
            else
            {
                RemoveOwned(menu); RemoveOwned(oldMenu); RemoveOwned(current); RemoveOwned(oldDesktop);
                TryRemoveEmpty(menuDirectory);
            }
            TryRemoveEmpty(oldDirectory);
            foreach (var folder in new[] { desktop, programs, menuDirectory, oldDirectory })
                if (Directory.Exists(folder)) Notify(0x1000, folder); // SHCNE_UPDATEDIR
            return 0;
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); Console.Error.WriteLine(error.Message); return 1; }
    }

    private static void TryRemoveEmpty(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any() &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) Directory.Delete(path);
    }

    private static IShellLink NewLink() => (IShellLink)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellClass, true)!)!;
    private static bool Owned(string path)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        var link = NewLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH; never resolve/search remote links
            var raw = Environment.ExpandEnvironmentVariables(target.ToString());
            var args = new StringBuilder(32768); link.GetArguments(args, args.Capacity);
            return args.Length == 0 && Path.IsPathFullyQualified(raw)
                && string.Equals(Path.GetFullPath(raw), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is COMException or ArgumentException or IOException) { return false; }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static void RemoveOwned(string path)
    {
        if (!Owned(path)) return;
        File.Delete(path);
        Notify(0x4, path); // SHCNE_DELETE (the previous installer only notified the new path)
    }

    private static void Ensure(string path)
    {
        bool existed = File.Exists(path);
        if (existed && !Owned(path)) throw new IOException("Shortcut name is already used by another target: " + path);
        var link = NewLink();
        string temp = Path.Combine(Path.GetDirectoryName(path)!, ".SECubemx-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            // Preserve user options on an owned shortcut (hotkey, window state etc.).
            var persist = (IPersistFile)link;
            if (existed) persist.Load(path, 2);
            link.SetPath(Exe); link.SetWorkingDirectory(AppContext.BaseDirectory); link.SetDescription(Name);
            link.SetIconLocation(File.Exists(VersionIcon) ? VersionIcon : IconFile, 0);
            var store = (IStore)link; Put(store, 5, AppId); store.Commit();
            persist.Save(temp, true);
        }
        catch { if (File.Exists(temp)) File.Delete(temp); throw; }
        finally { Marshal.FinalReleaseComObject(link); }
        try { File.Move(temp, path, existed); } finally { if (File.Exists(temp)) File.Delete(temp); }
        Notify(existed ? 0x2000u : 0x2u, path); // SHCNE_UPDATEITEM or SHCNE_CREATE
    }

    private static void Notify(uint ev, string path) => SHChangeNotify(ev, 0x2005, path, IntPtr.Zero); // PATHW | FLUSHNOWAIT
    private static void Put(IStore store, uint id, string value)
    {
        var key = new Key { Format = AppModel, Id = id };
        var pv = new Variant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(value) }; // VT_LPWSTR
        try { store.SetValue(ref key, ref pv); } finally { Marshal.FreeCoTaskMem(pv.Pointer); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Key { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct Variant
    { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStore
    {
        void GetCount(out uint count); void GetAt(uint index, out Key key); void GetValue(ref Key key, out Variant value);
        void SetValue(ref Key key, ref Variant value); void Commit();
    }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr id); void SetIDList(IntPtr id);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short value); void SetHotkey(short value);
        void GetShowCmd(out int value); void SetShowCmd(int value);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("shell32")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IStore store);
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern void SHChangeNotify(uint ev, uint flags, string path, IntPtr unused);
    [DllImport("user32")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr instance, string file, uint type, int width, int height, uint flags);
    [DllImport("user32")] private static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
