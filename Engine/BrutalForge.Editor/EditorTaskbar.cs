using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;
using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

internal static class EditorTaskbar
{
    // Use a fresh identity to replace the shell group that cached the old generic icon.
    internal const string ApplicationId = "BrutalForge.Editor.Desktop";
    internal static void Initialize()
    {
        if (OperatingSystem.IsWindows()) Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(ApplicationId));
    }
    internal static void Apply(GlfwWindow window)
    {
        BrutalForge.Runtime.Player.EngineWindowIcon.Apply(window);
        if (!OperatingSystem.IsWindows()) return;
        Apply(window.GetWin32Window());
    }
    internal static unsafe void RefreshPlatformWindows(GlfwWindow owner)
    {
        if (!OperatingSystem.IsWindows()) return;
        var main=owner.GetWin32Window();
        var large=SendMessageW(main,0x007F,1,0);
        var small=SendMessageW(main,0x007F,0,0);
        if (large==0 || small==0) return;
        var viewports=ImGui.GetPlatformIO().Viewports;
        for (var i=0;i<viewports.Count;i++)
        {
            var window=(nint)viewports[i].PlatformHandleRaw;
            if (window==0 || window==main) continue;
            if (SendMessageW(window,0x007F,1,0)==large && SendMessageW(window,0x007F,0,0)==small) continue;
            // ImGui creates secondary GLFW windows after startup. Their per-window default
            // icons override class icons, so each new HWND needs both WM_SETICON messages.
            // The main GLFW window owns these handles until platform windows are destroyed.
            SendMessageW(window,0x0080,1,large);
            SendMessageW(window,0x0080,0,small);
            Apply(window);
        }
    }
    private static readonly Guid AppModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    internal static void Apply(nint window)
    {
        if (!OperatingSystem.IsWindows() || window == 0)
            return;
        // Borderless editor windows need class icons as well as GLFW's window icons.
        var large=SendMessageW(window,0x007F,1,0);
        var small=SendMessageW(window,0x007F,0,0);
        if (large!=0) SetClassLongPtrW(window,-14,large);
        if (small!=0) SetClassLongPtrW(window,-34,small);
        var iid = typeof(IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref iid, out var store));
        try
        {
            // The shell limits this property to 260 characters. Prefab arguments
            // can exceed that; the taskbar should relaunch the editor itself.
            var command = '"' + Environment.ProcessPath + '"';
            if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
#pragma warning disable IL3000
                command += " \"" + System.Reflection.Assembly.GetEntryAssembly()!.Location + '"';
#pragma warning restore IL3000
            }
            Set(store, 2, command);
            Set(store, 4, "BrutalForge Editor");
            var icon = Path.Combine(AppContext.BaseDirectory, "Branding", "engine-icon.ico");
            Set(store, 3, icon + ",0");
            Set(store, 5, ApplicationId);
        }
        finally { Marshal.ReleaseComObject(store); }
    }
    private static void Set(IPropertyStore store, uint id, string text)
    {
        var key = new PropertyKey { Format = AppModel, Id = id };
        var value = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(text) };
        try
        {
            store.SetValue(ref key, ref value);
        }
        finally { Marshal.FreeCoTaskMem(value.Pointer); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format; public uint Id;
    }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd,uint message,nuint wParam,nint lParam);
    [DllImport("user32.dll")] private static extern nint SetClassLongPtrW(nint hwnd,int index,nint value);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(nint window, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
}
