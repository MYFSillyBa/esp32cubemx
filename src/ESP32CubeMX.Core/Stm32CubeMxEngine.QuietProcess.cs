using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ESP32CubeMX.Core;

public sealed partial class Stm32CubeMxEngine
{
    // The embedded CubeMX is a Swing application even in its documented -q mode.
    // Never attach it to the user's interactive desktop. Only run our fixed local
    // CubeMX/JRE invocation; there is no shell, input forwarding, desktop switch,
    // or way to answer an unexpected vendor prompt.
    private sealed class QuietCubeMx : IDisposable
    {
        internal Process Child { get; }
        internal StreamReader Output { get; }
        internal StreamReader Error { get; }
        private readonly PrivateDesktop? desktop;
        private QuietCubeMx(Process child, StreamReader output, StreamReader error, PrivateDesktop? desktop)
            => (Child, Output, Error, this.desktop) = (child, output, error, desktop);

        internal static QuietCubeMx Start(ProcessStartInfo info)
        {
            if (!OperatingSystem.IsWindows())
            {
                var child = Process.Start(info) ?? throw new IOException("STM32CubeMX 未能启动。");
                return new(child, child.StandardOutput, child.StandardError, null);
            }
            // This helper is deliberately specific to a quiet CubeMX script produced by this engine.
            if (!string.Equals(Path.GetFileName(info.FileName), "java.exe", StringComparison.OrdinalIgnoreCase)
                || info.ArgumentList.Count != 5 || info.ArgumentList[0] != "-DMX_SKIP_POPUP=true"
                || info.ArgumentList[1] != "-jar" || info.ArgumentList[3] != "-q"
                || !string.Equals(Path.GetFullPath(info.ArgumentList[2]), Path.Combine(info.WorkingDirectory, "STM32CubeMX.exe"), StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(info.ArgumentList[4]) != "script.txt")
                throw new InvalidOperationException("不支持的 STM32CubeMX 后台调用，未启动进程。");

            const uint desktopAccess = 0x0001 | 0x0002 | 0x0004 | 0x0040 | 0x0080; // read/create-window/create-menu/enumerate/write, NO switch or hook rights
            var desktopName = "ESP32CubeMX_Official_" + Guid.NewGuid().ToString("N");
            var desk = CreateDesktopW(desktopName, IntPtr.Zero, IntPtr.Zero, 0, desktopAccess, IntPtr.Zero);
            if (desk.IsInvalid) { var error=Marshal.GetLastWin32Error(); desk.Dispose(); throw new Win32Exception(error, "无法建立独立的 CubeMX 后台桌面。"); }
            AnonymousPipeServerStream? stdout = null, stderr = null;
            try
            {
                stdout = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                stderr = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                using var stdin = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                var handles = new[] { stdin.ClientSafePipeHandle.DangerousGetHandle(),
                    stdout.ClientSafePipeHandle.DangerousGetHandle(), stderr.ClientSafePipeHandle.DangerousGetHandle() };
                using var attr = new PipeHandles(handles);
                var si = new StartInfoEx
                {
                    Info = new StartInfo
                    {
                        Size = Marshal.SizeOf<StartInfoEx>(), Desktop = desktopName,
                        Flags = 0x100 | 1, Show = 0, StdIn = handles[0], StdOut = handles[1], StdErr = handles[2]
                    },
                    Attributes = attr.Address
                };
                static string Quoted(string text)
                {
                    if (text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
                        throw new InvalidDataException("后台命令路径包含无效字符。");
                    return "\"" + text + "\"";
                }
                var command = new StringBuilder(string.Join(" ", new[]{info.FileName}.Concat(info.ArgumentList).Select(Quoted)));
                if (!CreateProcessW(info.FileName, command, IntPtr.Zero, IntPtr.Zero, true,
                        0x08000000u | 0x00080000u /* NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT */,
                        IntPtr.Zero, info.WorkingDirectory, ref si, out var pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法在独立桌面启动 STM32CubeMX。");
                using var ownProcess = new SafeFileHandle(pi.Process, true);
                using var ownThread = new SafeFileHandle(pi.Thread, true);
                Process? child = null;
                try
                {
                    child = Process.GetProcessById(pi.ProcessId);
                    _ = child.Handle; // bind the PID while the native process handle is still held
                    stdout.DisposeLocalCopyOfClientHandle(); stderr.DisposeLocalCopyOfClientHandle();
                    stdin.DisposeLocalCopyOfClientHandle(); // stdin is disposed on return; the vendor receives EOF
                    return new(child, new StreamReader(stdout, Encoding.UTF8), new StreamReader(stderr, Encoding.UTF8), desk);
                }
                catch
                {
                    // Only the handle returned by our own CreateProcessW call, never a process looked up by name.
                    TerminateProcess(ownProcess, 1); child?.Dispose(); throw;
                }
            }
            catch { stdout?.Dispose(); stderr?.Dispose(); desk.Dispose(); throw; }
        }

        // A genuine blocking dialog is never clicked or dismissed. Fail the owned CLI
        // operation instead of letting an invisible question wait indefinitely.
        internal async Task WatchForPromptAsync(Action<string> blocked, CancellationToken token)
        {
            if (desktop is null || !OperatingSystem.IsWindows()) return;
            IntPtr observed = IntPtr.Zero;
            var age = new Stopwatch();
            try
            {
                while (!token.IsCancellationRequested && !Child.HasExited)
                {
                    await Task.Delay(650, token).ConfigureAwait(false);
                    (var hwnd, var title) = FindOwnedDialog();
                    if (hwnd == IntPtr.Zero || hwnd != observed)
                    { observed = hwnd; age.Restart(); continue; }
                    bool knownQuestion = title.Contains("TrustZone", StringComparison.OrdinalIgnoreCase)
                        || title.Contains("confirm", StringComparison.OrdinalIgnoreCase)
                        || title.Contains("确认", StringComparison.Ordinal) || title.Contains("选择", StringComparison.Ordinal);
                    // Ordinary transient vendor progress dialogs have time to finish.
                    // Other modal windows must stay pending for a full minute to trigger this protection.
                    if (age.Elapsed < TimeSpan.FromSeconds(knownQuestion ? 4 : 60)) continue;
                    blocked("官方 STM32CubeMX 在后台等待额外的窗口选择，操作已停止，未代为确认。请检查当前工程上下文或导入已保存的官方 .ioc。");
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (InvalidOperationException) when (Child.HasExited) { }
        }

        private (IntPtr Window, string Title) FindOwnedDialog()
        {
            if (desktop is null) return default;
            IntPtr match = IntPtr.Zero; string title = "";
            EnumDesktopWindows(desktop, (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != (uint)Child.Id || !IsWindowVisible(hwnd)) return true;
                var cls = new StringBuilder(128); GetClassNameW(hwnd, cls, cls.Capacity);
                var name = cls.ToString();
                if (name != "SunAwtDialog" && name != "SunAwtFileDialog" && name != "#32770") return true;
                var owner = GetWindow(hwnd, 4 /* GW_OWNER */);
                var b = new StringBuilder(160); GetWindowTextW(hwnd, b, b.Capacity);
                // Inspect only a modal window on the desktop created for *this* process.
                // Do not collect other window titles, traverse the interactive desktop, or send any window message.
                if (owner == IntPtr.Zero || IsWindowEnabled(owner))
                { if (!b.ToString().Contains("TrustZone", StringComparison.OrdinalIgnoreCase)) return true; }
                match = hwnd; title = b.ToString(); return false;
            }, IntPtr.Zero);
            return (match, title);
        }

        public void Dispose()
        {
            try { Output.Dispose(); Error.Dispose(); }
            finally { Child.Dispose(); desktop?.Dispose(); }
        }

        private sealed class PipeHandles : IDisposable
        {
            internal IntPtr Address { get; }
            private readonly IntPtr handles;
            private bool initialized;
            internal PipeHandles(IntPtr[] values)
            {
                nuint size = 0;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                Address = Marshal.AllocHGlobal(checked((nint)size));
                try
                {
                    handles = Marshal.AllocHGlobal(values.Length * IntPtr.Size);
                    if (!InitializeProcThreadAttributeList(Address, 1, 0, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    initialized = true; Marshal.Copy(values, 0, handles, values.Length);
                    // Restrict inherited handles to these three pipe clients. No user handles or desktop handle leak.
                    if (!UpdateProcThreadAttribute(Address, 0, (nuint)0x20002, handles,
                        (nuint)(values.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                catch { Dispose(); throw; }
            }
            public void Dispose()
            {
                if (initialized) DeleteProcThreadAttributeList(Address);
                Marshal.FreeHGlobal(handles); Marshal.FreeHGlobal(Address);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct StartInfo
        {
            public int Size;
            public IntPtr Reserved;
            [MarshalAs(UnmanagedType.LPWStr)] public string Desktop;
            public IntPtr Title; public uint X,Y,W,H,CharsX,CharsY,Fill,Flags;
            public ushort Show,ReservedBytes;
            public IntPtr ReservedData,StdIn,StdOut,StdErr;
        }
        [StructLayout(LayoutKind.Sequential)] private struct StartInfoEx { public StartInfo Info; public IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process,Thread; public int ProcessId,ThreadId; }
        private sealed class PrivateDesktop : SafeHandleZeroOrMinusOneIsInvalid
        {
            public PrivateDesktop() : base(true) { }
            protected override bool ReleaseHandle() => CloseDesktop(handle);
        }
        private delegate bool WindowEnumeration(IntPtr window, IntPtr arg);

        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern PrivateDesktop CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(PrivateDesktop desktop, WindowEnumeration callback, IntPtr arg);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint cmd);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int GetClassNameW(IntPtr window, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool CreateProcessW(string app, StringBuilder command, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string dir, ref StartInfoEx startup, out ProcessInfo process);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref nuint size);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr prev, IntPtr result);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    }
}
