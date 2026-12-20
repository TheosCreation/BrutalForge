using Brutal.NativeFileDialogApi;
using BrutalForge.Runtime.Platform;

namespace BrutalForge.Editor;

/// <summary>
/// Desktop file picking for players (<see cref="FilePicker"/>) through the native file dialog. Players that reference the
/// shared Authoring library call <see cref="Register"/> at startup; Android hosts register their own picker instead.
/// </summary>
public static class NativeFilePicker
{
    private static bool initialized;

    /// <summary>Makes <see cref="FilePicker"/> use the native file dialog, unless the platform host already set a picker.</summary>
    public static void Register()
    {
        if (OperatingSystem.IsAndroid() || FilePicker.Handler != null) return;
        FilePicker.Handler = request => OperatingSystem.IsWindows() ? PickOnDialogThread(request) : Task.FromResult(Pick(request));
    }

    // The Windows file dialog is a COM object that needs a single-threaded apartment; the game thread is multithreaded,
    // where the dialog and shell extensions loaded into it can crash the process. Each pick gets its own STA thread
    // (the game keeps running; the task completes when the dialog closes).
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task<IReadOnlyList<string>> PickOnDialogThread(FilePickRequest request)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                NativeFileDialog.Initialize();
                try { completion.SetResult(Open(request)); }
                finally { NativeFileDialog.Shutdown(); }
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "File picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    // Elsewhere the dialog is modal and runs on the calling (game) thread; one file per pick.
    private static IReadOnlyList<string> Pick(FilePickRequest request)
    {
        if (!initialized)
        {
            NativeFileDialog.Initialize();
            initialized = true;
        }
        return Open(request);
    }

    private static IReadOnlyList<string> Open(FilePickRequest request)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var spec = string.Join(',', request.Extensions.Select(extension => extension.TrimStart('.')));
        var path = spec.Length > 0
            ? NativeFileDialog.OpenDialog(new FileDialogInfo { DefaultPath = folder, FilterList = [new FilterItem { Name = request.Title, Spec = spec }] }, out var result)
            : NativeFileDialog.OpenDialog(new FileDialogInfo { DefaultPath = folder }, out result);
        return result switch
        {
            NativeFileDialog.Result.Okay => [path],
            NativeFileDialog.Result.Cancel => [],
            _ => throw new IOException("The file picker could not open.")
        };
    }
}
