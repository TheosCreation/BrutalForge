using Android.App;
using Android.Content.Res;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Views;
using Android.Widget;
using BrutalForge.Runtime;

namespace BrutalForge.Android;

/// <summary>
/// Hosts a BrutalForge player on Android. A game's generated Android head derives from it, marks the derived class as
/// the launcher activity and implements <see cref="RunPlayer"/> by calling the game's player entry point.
/// </summary>
/// <remarks>
/// <para>
/// The player runs exactly as on desktop, on its own thread (the OpenGL ES thread): it opens a GLFW window, and the
/// Android platform backend (libglfw.so) turns that into this activity's surface. This class only hands over the
/// surface, input and lifecycle. The game thread blocks in glfwSwapBuffers while the activity is in the background.
/// </para>
/// <para>
/// Content: the APK carries the player's <c>&lt;name&gt;_Data</c> folder as assets under <c>Content/</c>, listed in
/// <c>Content/files.txt</c>. It is unpacked into app storage on first start and whenever that list changes, and
/// becomes <see cref="EnginePaths.ContentRoot"/>.
/// </para>
/// </remarks>
public abstract class BrutalForgeActivity : Activity, ISurfaceHolderCallback, global::Android.Hardware.Input.InputManager.IInputDeviceListener,
    global::Android.Hardware.Display.DisplayManager.IDisplayListener, View.IOnApplyWindowInsetsListener
{
    private const string LogTag = "BrutalForge";
    private SurfaceView? surfaceView;
    // One player per process: Android recreates the activity (screen on/off, multi-window) while the game keeps running.
    private static Thread? gameThread;
    private readonly Dictionary<int, GamepadState> gamepads = [];
    // The highest refresh rate the display offers at its current resolution; 0 until known.
    private float highestRefreshRate;

    /// <summary>The activity on screen, or null before the first one is created. Android recreates the activity while the game
    /// keeps running, so plugins that need an <see cref="Activity"/> (sign-in, platform UI) read this each time.</summary>
    public static Activity? Current { get; private set; }

    /// <summary>Runs the game's player with <paramref name="args"/> on the game thread; returns when the game quits.</summary>
    protected abstract void RunPlayer(string[] args);

    /// <summary>
    /// Name of the folder in app storage the content is unpacked into. Use the player's <c>&lt;AssemblyName&gt;_Data</c>
    /// name: the engine derives per-game folder names from it, as on desktop.
    /// </summary>
    protected virtual string ContentFolderName => "Content";

    /// <summary>Command-line arguments for the player.</summary>
    protected virtual string[] PlayerArguments => [];

    /// <summary>The intent action Firebase Test Lab uses to start a Game Loop test.</summary>
    public const string TestLoopAction = "com.google.intent.action.TEST_LOOP";

    /// <summary>
    /// Extra player arguments for Game Loop test <paramref name="scenario"/> (1-based, Test Lab's <c>--scenario-numbers</c>),
    /// for example a level to load. Return an empty array for scenarios the game does not define.
    /// </summary>
    protected virtual string[] TestLoopArguments(int scenario) => [];

    /// <summary>How long a Game Loop test runs, counted from launch (content unpacking included), before the app closes itself.</summary>
    protected virtual int TestLoopSeconds => 120;

    private static string[]? playerArguments;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
        AndroidPlatformServices.Install();
        StartDiagnostics();
        ApplyIntentEnvironment();
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen);
        RequestHighestRefreshRate();
        (GetSystemService(DisplayService) as global::Android.Hardware.Display.DisplayManager)?.RegisterDisplayListener(this, null);
        ReportRefreshRate();
        surfaceView = new GameSurfaceView(this) { Focusable = true, FocusableInTouchMode = true };
        surfaceView.Holder?.AddCallback(this);
        surfaceView.SetOnApplyWindowInsetsListener(this);
        SetContentView(surfaceView);
        surfaceView.RequestFocus();
        HideSystemBars();
        if (gameThread != null)
            return;
        playerArguments = PlayerArguments;
        StartTestLoop();
        // A big stack: the desktop main thread has 8 MB and deep scene loading relies on it.
        gameThread = new Thread(GameMain, 16 * 1024 * 1024) { Name = "BrutalForge game" };
        gameThread.Start();
    }

    private void GameMain()
    {
        try
        {
            // Android has no application folder (AppContext.BaseDirectory is empty). Use the folder the content is unpacked
            // into, so the layout matches a desktop player: <base>/<name>_Data. Set before any engine code runs.
            var files = FilesDir!.AbsolutePath;
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", files + Path.DirectorySeparatorChar);
            Trace("unpacking content");
            var content = ContentUnpacker.Unpack(Assets!, Path.Combine(files, ContentFolderName));
            Trace($"content ready in {content}");
            EnginePaths.UseContentRoot(content);
            Directory.SetCurrentDirectory(content);
            // Content-relative file arguments (Game Loop scenarios) become absolute under the content root. Resolving them
            // against the working folder would give /data/data/... (symlinks resolved), which games compare unequal to
            // the content root's /data/user/0/... paths.
            if (playerArguments != null)
                playerArguments = [.. playerArguments.Select(arg => !Path.IsPathRooted(arg) && File.Exists(Path.Combine(content, arg)) ? Path.Combine(content, arg) : arg)];
            Trace("starting the player");
            RunPlayer(playerArguments ?? PlayerArguments);
            Trace("the player exited");
        }
        catch (Exception error)
        {
            ReportCrash(error);
            return;
        }
        RunOnUiThread(Exit);
    }

    /// <summary>
    /// Closes the app for good. The engine keeps process-wide state (the game thread, GL context, plugins), so an activity
    /// started again in the same process would find the old, finished game and show a black screen; end the process instead.
    /// </summary>
    private void Exit()
    {
        FinishAndRemoveTask();
        global::Android.OS.Process.KillProcess(global::Android.OS.Process.MyPid());
    }

    /// <summary>
    /// Firebase Test Lab Game Loop tests start the activity with <see cref="TestLoopAction"/> and a <c>scenario</c> extra. The
    /// player then gets that scenario's <see cref="TestLoopArguments"/>, logs frame figures to logcat every 2 seconds
    /// (BRUTALFORGE_FRAME_LOG) and the app closes after <see cref="TestLoopSeconds"/>, which ends the test.
    /// </summary>
    private void StartTestLoop()
    {
        if (Intent?.Action != TestLoopAction)
            return;
        var scenario = Intent.GetIntExtra("scenario", 1);
        // Scenario entries of the form BRUTALFORGE_NAME=value set environment variables (renderer switches, diagnostics).
        var arguments = TestLoopArguments(scenario);
        foreach (var setting in arguments.Where(arg => arg.StartsWith("BRUTALFORGE_", StringComparison.Ordinal) && arg.Contains('=')))
        {
            var split = setting.IndexOf('=');
            System.Environment.SetEnvironmentVariable(setting[..split], setting[(split + 1)..]);
        }
        playerArguments = [.. PlayerArguments, .. arguments.Where(arg => !(arg.StartsWith("BRUTALFORGE_", StringComparison.Ordinal) && arg.Contains('=')))];
        if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("BRUTALFORGE_FRAME_LOG")))
            System.Environment.SetEnvironmentVariable("BRUTALFORGE_FRAME_LOG", "2");
        Trace($"Game Loop test scenario {scenario}: {string.Join(' ', arguments)}; closing in {TestLoopSeconds} s");
        new Handler(Looper.MainLooper!).PostDelayed(() =>
        {
            Trace("Game Loop test finished");
            Exit();
        }, TestLoopSeconds * 1000L);
    }

    /// <summary>
    /// Debuggable builds only: string extras named BRUTALFORGE_* on the launch intent become environment variables, the way
    /// desktop players are configured, e.g. <c>adb shell am start -n &lt;package&gt;/&lt;activity&gt; --es BRUTALFORGE_FRAME_LOG 2</c>.
    /// </summary>
    private void ApplyIntentEnvironment()
    {
        if (gameThread != null || ApplicationInfo == null || (ApplicationInfo.Flags & global::Android.Content.PM.ApplicationInfoFlags.Debuggable) == 0
            || Intent?.Extras is not { } extras)
            return;
        foreach (var key in extras.KeySet() ?? [])
            if (key.StartsWith("BRUTALFORGE_", StringComparison.Ordinal) && extras.GetString(key) is { } value)
            {
                System.Environment.SetEnvironmentVariable(key, value);
                Trace($"{key}={value}");
            }
    }

    // ---- Diagnostics ----
    // Startup steps go to logcat (tag BrutalForge) and to startup.log; a crash goes to crash.txt and is shown on screen.
    // Both files are in the app's external files folder (Android/data/<application id>/files), readable over USB.

    private string? diagnosticsFolder;
    private int crashShown;

    private static int nativeResolverInstalled;

    /// <summary>
    /// Lets bindings that load a library by name (NativeLibrary.Load("glfw", ...)) find the APK's native libraries: the
    /// CoreCLR host does not search the app's native library folder for them. Installs from an App Bundle (Google Play)
    /// keep the libraries uncompressed inside the APK (extractNativeLibs=false), so that folder is empty; then the
    /// library is loaded by its file name, which the Android linker resolves inside the APK (lib/&lt;abi&gt;/).
    /// </summary>
    private void InstallNativeLibraryResolver()
    {
        if (Interlocked.Exchange(ref nativeResolverInstalled, 1) != 0)
            return;
        var folder = ApplicationInfo?.NativeLibraryDir;
        System.Runtime.Loader.AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
        {
            var file = Path.GetFileName(name);
            string[] candidates = [file, "lib" + file + ".so", file + ".so"];
            nint handle;
            if (folder != null)
                foreach (var candidate in candidates)
                {
                    var path = Path.Combine(folder, candidate);
                    if (File.Exists(path) && System.Runtime.InteropServices.NativeLibrary.TryLoad(path, out handle))
                        return handle;
                }
            foreach (var candidate in candidates)
                if (candidate.EndsWith(".so", StringComparison.Ordinal) && System.Runtime.InteropServices.NativeLibrary.TryLoad(candidate, out handle))
                    return handle;
            return 0;
        };
    }

    private void StartDiagnostics()
    {
        InstallNativeLibraryResolver();
        diagnosticsFolder = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir?.AbsolutePath;
        try
        {
            if (diagnosticsFolder != null)
                File.WriteAllText(Path.Combine(diagnosticsFolder, "startup.log"), $"{DateTime.Now:O} {Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt}), {Build.SupportedAbis?.FirstOrDefault()}\n");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
        {
            ReportCrash(e.Exception);
            e.Handled = true;
        };
    }

    /// <summary>Records a startup step (logcat and startup.log), so a native crash still shows how far startup got.</summary>
    protected void Trace(string step)
    {
        Log.Info(LogTag, step);
        try
        {
            if (diagnosticsFolder != null)
                File.AppendAllText(Path.Combine(diagnosticsFolder, "startup.log"), $"{DateTime.Now:HH:mm:ss.fff} {step}\n");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void ReportCrash(Exception error)
    {
        var text = $"{DateTime.Now:O}\n{error}";
        Log.Error(LogTag, $"The player stopped with an error: {text}");
        try
        {
            if (diagnosticsFolder != null)
                File.WriteAllText(Path.Combine(diagnosticsFolder, "crash.txt"), text);
        }
        catch (Exception fileError) when (fileError is IOException or UnauthorizedAccessException) { }
        if (Interlocked.Exchange(ref crashShown, 1) != 0)
            return;
        RunOnUiThread(() =>
        {
            var message = new TextView(this) { Text = text, TextSize = 12 };
            message.SetTextIsSelectable(true);
            message.SetPadding(32, 16, 32, 16);
            var scroll = new ScrollView(this);
            scroll.AddView(message);
            new AlertDialog.Builder(this)
                .SetTitle("The game stopped with an error")!
                .SetView(scroll)!
                .SetCancelable(false)!
                .SetPositiveButton("Close", (_, _) => Exit())!
                .Show();
        });
    }

    private AlertDialog? problemDialog;
    private TextView? problemText;

    /// <summary>
    /// Shows a problem the game keeps running through (<see cref="Runtime.Platform.ProblemReports"/>), such as a shader this
    /// GPU rejects, with a button that copies the details, so testers can send them without a USB cable. Reports that
    /// arrive while it is open are added to it. UI thread.
    /// </summary>
    internal void ShowProblem(string title, string details)
    {
        var entry = $"{title}\n{details}";
        if (problemDialog is { IsShowing: true } && problemText != null)
        {
            problemText.Text = problemText.Text + "\n\n" + entry;
            return;
        }
        problemText = new TextView(this) { Text = $"{Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}\n\n{entry}", TextSize = 12 };
        problemText.SetTextIsSelectable(true);
        problemText.SetPadding(32, 16, 32, 16);
        var scroll = new ScrollView(this);
        scroll.AddView(problemText);
        problemDialog = new AlertDialog.Builder(this)
            .SetTitle("Something went wrong (the game keeps running)")!
            .SetView(scroll)!
            .SetPositiveButton("Continue", (_, _) => HideSystemBars())!
            .SetNeutralButton("Copy", (_, _) =>
            {
                if (GetSystemService(ClipboardService) is global::Android.Content.ClipboardManager clipboard && problemText != null)
                    clipboard.PrimaryClip = global::Android.Content.ClipData.NewPlainText("Problem report", problemText.Text);
                HideSystemBars();
            })!
            .Show();
    }

    private void HideSystemBars()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && Window?.InsetsController is { } insets)
        {
            insets.Hide(WindowInsets.Type.SystemBars());
            insets.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
        else if (Window?.DecorView is { } decor)
        {
#pragma warning disable CA1422 // The pre-R way, for older devices.
            decor.SystemUiFlags = SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky
                | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutStable;
#pragma warning restore CA1422
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
            HideSystemBars();
        AndroidPlatform.SetFocus(hasFocus ? 1 : 0);
    }

    protected override void OnPause()
    {
        AndroidPlatform.SetFocus(0);
        // The game thread stops at its next frame, but the audio device keeps playing on its own thread.
        Runtime.Audio.AudioEngine.SetOutputSuspended(true);
        DeviceManager?.UnregisterInputDeviceListener(this);
        base.OnPause();
    }

    protected override void OnResume()
    {
        base.OnResume();
        // Some vendors drop the app's display mode request while it is in the background.
        RequestHighestRefreshRate();
        ReportRefreshRate();
        AndroidPlatform.SetFocus(1);
        Runtime.Audio.AudioEngine.SetOutputSuspended(false);
        // Controllers count as connected as soon as Android reports them, so the game can switch to them (and hide the
        // touch controls) before their first button press.
        DeviceManager?.RegisterInputDeviceListener(this, null);
        foreach (var id in InputDevice.GetDeviceIds() ?? [])
            OnInputDeviceAdded(id);
        ReportKeyboards();
    }

    /// <summary>
    /// Tells the engine whether a hardware keyboard is attached (<see cref="Runtime.Input.PhysicalKeyboard"/>): a full
    /// (alphabetic) one that is not the phone's own virtual or built-in keys.
    /// </summary>
    private static void ReportKeyboards()
    {
        var attached = false;
        foreach (var id in InputDevice.GetDeviceIds() ?? [])
            if (InputDevice.GetDevice(id) is { IsVirtual: false } device && device.KeyboardType == InputKeyboardType.Alphabetic
                && (!OperatingSystem.IsAndroidVersionAtLeast(29) || device.IsExternal))
                attached = true;
        Runtime.Input.PhysicalKeyboard.Report(attached);
    }

    private global::Android.Hardware.Input.InputManager? DeviceManager => GetSystemService(InputService) as global::Android.Hardware.Input.InputManager;

    public void OnInputDeviceAdded(int deviceId)
    {
        // Only external controllers: some phones expose built-in shoulder triggers as a gamepad, which must not hide
        // the touch controls. Built-in ones still work once used.
        if (InputDevice.GetDevice(deviceId) is { } device && AndroidInputMapping.IsGamepad(device) && !device.IsVirtual
            && (!OperatingSystem.IsAndroidVersionAtLeast(29) || device.IsExternal))
            Gamepad(device).Publish();
        ReportKeyboards();
    }

    public void OnInputDeviceRemoved(int deviceId)
    {
        if (gamepads.Remove(deviceId, out var pad))
            pad.Disconnect();
        ReportKeyboards();
    }

    public void OnInputDeviceChanged(int deviceId) => ReportKeyboards();

    /// <summary>Shows or hides the on-screen keyboard for the game's text fields (UI thread).</summary>
    internal void SetKeyboardVisible(bool visible)
    {
        if (surfaceView == null || GetSystemService(InputMethodService) is not global::Android.Views.InputMethods.InputMethodManager keyboard)
            return;
        if (visible)
        {
            surfaceView.RequestFocus();
            keyboard.RestartInput(surfaceView);
            var shown = keyboard.ShowSoftInput(surfaceView, 0);
            Log.Info(LogTag, $"show on-screen keyboard: {shown}, focused {surfaceView.IsFocused}");
        }
        else
        {
            keyboard.HideSoftInputFromWindow(surfaceView.WindowToken, global::Android.Views.InputMethods.HideSoftInputFlags.None);
            HideSystemBars();
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        if (!AndroidPlatformServices.OnActivityResult(this, requestCode, resultCode, data))
            base.OnActivityResult(requestCode, resultCode, data);
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
            Current = null;
        (GetSystemService(DisplayService) as global::Android.Hardware.Display.DisplayManager)?.UnregisterDisplayListener(this);
        if (IsFinishing)
            AndroidPlatform.RequestClose();
        base.OnDestroy();
    }

    public override void OnConfigurationChanged(Configuration newConfig) => base.OnConfigurationChanged(newConfig);

    /// <summary>
    /// Android runs apps at 60 Hz unless they ask for more, even on 120/144/165 Hz panels and with vsync off. Pick the
    /// display mode with the highest refresh rate at the current resolution. The game surface also votes for that rate
    /// (<see cref="RequestSurfaceFrameRate"/>): on Android 11+ the per-surface vote is what the refresh rate policy follows.
    /// Vsync then caps the game at the panel's rate; with vsync off the game runs uncapped.
    /// </summary>
    private void RequestHighestRefreshRate()
    {
        if (Window is not { } window || !OperatingSystem.IsAndroidVersionAtLeast(23))
            return;
        var display = OperatingSystem.IsAndroidVersionAtLeast(30) ? Display : WindowManager?.DefaultDisplay;
        if (display?.GetMode() is not { } current || display.GetSupportedModes() is not { } modes)
            return;
        var best = current;
        foreach (var mode in modes)
            if (mode.PhysicalWidth == current.PhysicalWidth && mode.PhysicalHeight == current.PhysicalHeight && mode.RefreshRate > best.RefreshRate)
                best = mode;
        highestRefreshRate = best.RefreshRate;
        var attributes = window.Attributes;
        if (attributes == null || (attributes.PreferredDisplayModeId == best.ModeId && attributes.PreferredRefreshRate == best.RefreshRate))
            return;
        attributes.PreferredDisplayModeId = best.ModeId;
        attributes.PreferredRefreshRate = best.RefreshRate;
        window.Attributes = attributes;
        Trace($"display mode {best.PhysicalWidth}x{best.PhysicalHeight} @ {best.RefreshRate:0} Hz (current {current.RefreshRate:0} Hz)");
    }

    /// <summary>
    /// Tells the engine the rate the panel runs at now (<see cref="Runtime.Rendering.DisplayRefreshRate"/>). It can differ from
    /// the mode requested: the system or a vendor's game mode (Red Magic's Game Space pins games to 60 Hz unless the
    /// player picks more) has the last word, and may change it while the game runs.
    /// </summary>
    private void ReportRefreshRate()
    {
        var display = OperatingSystem.IsAndroidVersionAtLeast(30) ? Display : WindowManager?.DefaultDisplay;
        if (display != null)
            Runtime.Rendering.DisplayRefreshRate.Report(display.RefreshRate);
    }

    void global::Android.Hardware.Display.DisplayManager.IDisplayListener.OnDisplayChanged(int displayId) => ReportRefreshRate();

    /// <summary>
    /// Tells the engine which edges of the game's window the screen cuts (<see cref="Runtime.Rendering.DisplaySafeArea"/>):
    /// camera cut-outs and, on Android 12+, rounded corners. A corner of radius r centred at (cx, cy) clips a top left
    /// rectangle unless it starts at least cx - r/sqrt(2) across and cy - r/sqrt(2) down; the other corners mirror that.
    /// </summary>
    /// <remarks>
    /// Read from the window's root insets whenever the surface changes size: the decor view can consume dispatched insets
    /// before they reach the game's view, so the listener alone may never run.
    /// </remarks>
    WindowInsets View.IOnApplyWindowInsetsListener.OnApplyWindowInsets(View view, WindowInsets insets)
    {
        ReportSafeArea(insets, view.Width, view.Height);
        return view.OnApplyWindowInsets(insets) ?? insets;
    }

    private void ReportSafeArea(WindowInsets? insets, int viewWidth, int viewHeight)
    {
        if (insets == null || viewWidth <= 0 || viewHeight <= 0)
        {
            Trace($"safe area unknown (insets {(insets == null ? "missing" : "present")}, view {viewWidth}x{viewHeight})");
            return;
        }
        try
        {
            float left = 0, top = 0, right = 0, bottom = 0;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var cutout = insets.GetInsetsIgnoringVisibility(WindowInsets.Type.DisplayCutout());
                (left, top, right, bottom) = (cutout.Left, cutout.Top, cutout.Right, cutout.Bottom);
            }
            else if (OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is { } cutout)
                (left, top, right, bottom) = (cutout.SafeInsetLeft, cutout.SafeInsetTop, cutout.SafeInsetRight, cutout.SafeInsetBottom);
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                const float Diagonal = 0.70710678f;
                float width = viewWidth, height = viewHeight;
                void Corner(RoundedCornerPosition position, bool atLeft, bool atTop)
                {
                    if (insets.GetRoundedCorner((int)position) is not { } corner || corner.Center is not { } centre)
                        return;
                    var reach = corner.Radius * Diagonal;
                    var across = atLeft ? centre.X - reach : width - (centre.X + reach);
                    var down = atTop ? centre.Y - reach : height - (centre.Y + reach);
                    if (atLeft) left = Math.Max(left, across); else right = Math.Max(right, across);
                    if (atTop) top = Math.Max(top, down); else bottom = Math.Max(bottom, down);
                }
                Corner(RoundedCornerPosition.TopLeft, true, true);
                Corner(RoundedCornerPosition.TopRight, false, true);
                Corner(RoundedCornerPosition.BottomLeft, true, false);
                Corner(RoundedCornerPosition.BottomRight, false, false);
            }
            Runtime.Rendering.DisplaySafeArea.Report(left, top, right, bottom, viewWidth, viewHeight);
            Trace($"safe area insets {left:0} {top:0} {right:0} {bottom:0} of {viewWidth}x{viewHeight}");
        }
        catch (Exception error)
        {
            Log.Warn(LogTag, $"Could not read the window insets: {error.Message}");
        }
    }
    void global::Android.Hardware.Display.DisplayManager.IDisplayListener.OnDisplayAdded(int displayId) { }
    void global::Android.Hardware.Display.DisplayManager.IDisplayListener.OnDisplayRemoved(int displayId) { }

    /// <summary>
    /// Asks the compositor to run the display at <see cref="highestRefreshRate"/> while <paramref name="surface"/> (a JNI
    /// reference to the game's android.view.Surface) is shown. Android 11+; earlier versions only use the display mode.
    /// </summary>
    private void RequestSurfaceFrameRate(nint surface)
    {
        if (highestRefreshRate <= 0 || !OperatingSystem.IsAndroidVersionAtLeast(30))
            return;
        var surfaceClass = JNIEnv.GetObjectClass(surface);
        try
        {
            // Surface.FRAME_RATE_COMPATIBILITY_DEFAULT (0): the app renders at this rate. CHANGE_FRAME_RATE_ALWAYS (1):
            // switch even when the change is visible (games prefer the higher rate over a seamless switch).
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
                JNIEnv.CallVoidMethod(surface, JNIEnv.GetMethodID(surfaceClass, "setFrameRate", "(FII)V"),
                    new JValue(highestRefreshRate), new JValue(0), new JValue(1));
            else
                JNIEnv.CallVoidMethod(surface, JNIEnv.GetMethodID(surfaceClass, "setFrameRate", "(FI)V"),
                    new JValue(highestRefreshRate), new JValue(0));
            Trace($"surface frame rate {highestRefreshRate:0} Hz");
        }
        catch (Java.Lang.Throwable error)
        {
            Trace($"surface frame rate request failed: {error.Message}");
        }
        finally
        {
            JNIEnv.DeleteLocalRef(surfaceClass);
        }
    }

    // ---- Surface ----

    public void SurfaceCreated(ISurfaceHolder holder) => HandSurface(holder);

    public void SurfaceChanged(ISurfaceHolder holder, [GeneratedEnum] global::Android.Graphics.Format format, int width, int height)
    {
        HandSurface(holder);
        AndroidPlatform.WindowResized();
        // The safe area is measured against the surface's size, which may not have been known when the insets first arrived.
        ReportSafeArea(surfaceView?.RootWindowInsets, width, height);
    }

    public void SurfaceDestroyed(ISurfaceHolder holder) => AndroidPlatform.SetWindow(0, 0);

    private void HandSurface(ISurfaceHolder holder)
    {
        // Ask Java for the surface directly (a fresh local reference): holder.Surface can return a cached managed peer
        // whose global reference was already deleted and reused (CheckJNI aborts on it; release reads the wrong object).
        var holderClass = JNIEnv.GetObjectClass(holder.Handle);
        var surface = JNIEnv.CallObjectMethod(holder.Handle, JNIEnv.GetMethodID(holderClass, "getSurface", "()Landroid/view/Surface;"));
        JNIEnv.DeleteLocalRef(holderClass);
        if (surface == 0)
            return;
        RequestSurfaceFrameRate(surface);
        var window = AndroidPlatform.ANativeWindow_fromSurface(JNIEnv.Handle, surface);
        JNIEnv.DeleteLocalRef(surface);
        if (window == 0)
            return;
        // The backend takes its own reference.
        AndroidPlatform.SetWindow(window, Resources?.DisplayMetrics?.Density ?? 1);
        AndroidPlatform.ANativeWindow_release(window);
    }

    // ---- Touch and mouse ----

    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e == null)
            return base.DispatchTouchEvent(e);
        if (e.IsFromSource(InputSourceType.Mouse))
            return DispatchMouse(e) || base.DispatchTouchEvent(e);
        var action = e.ActionMasked;
        switch (action)
        {
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
            case MotionEventActions.Up:
            case MotionEventActions.PointerUp:
            {
                var index = e.ActionIndex;
                var kind = action is MotionEventActions.Down or MotionEventActions.PointerDown ? AndroidPlatform.TouchDown : AndroidPlatform.TouchUp;
                AndroidPlatform.PushTouch(e.GetPointerId(index), kind, e.GetX(index), e.GetY(index));
                break;
            }
            case MotionEventActions.Move:
                for (var i = 0; i < e.PointerCount; i++)
                    AndroidPlatform.PushTouch(e.GetPointerId(i), AndroidPlatform.TouchMove, e.GetX(i), e.GetY(i));
                break;
            case MotionEventActions.Cancel:
                for (var i = 0; i < e.PointerCount; i++)
                    AndroidPlatform.PushTouch(e.GetPointerId(i), AndroidPlatform.TouchCancel, e.GetX(i), e.GetY(i));
                break;
        }
        return true;
    }

    private static bool DispatchMouse(MotionEvent e)
    {
        switch (e.ActionMasked)
        {
            case MotionEventActions.Move:
            case MotionEventActions.HoverMove:
                AndroidPlatform.PushMouseMove(e.GetX(), e.GetY());
                return true;
            case MotionEventActions.ButtonPress:
            case MotionEventActions.ButtonRelease:
                var button = e.ActionButton switch { MotionEventButtonState.Secondary => 1, MotionEventButtonState.Tertiary => 2, _ => 0 };
                AndroidPlatform.PushMouseMove(e.GetX(), e.GetY());
                AndroidPlatform.PushMouseButton(button, e.ActionMasked == MotionEventActions.ButtonPress ? AndroidPlatform.Press : AndroidPlatform.Release, 0);
                return true;
            case MotionEventActions.Scroll:
                AndroidPlatform.PushScroll(e.GetAxisValue(Axis.Hscroll), e.GetAxisValue(Axis.Vscroll));
                return true;
        }
        return false;
    }

    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e == null)
            return base.DispatchGenericMotionEvent(e);
        if (e.IsFromSource(InputSourceType.Mouse) && DispatchMouse(e))
            return true;
        if (AndroidInputMapping.IsGamepad(e.Device) && e.ActionMasked == MotionEventActions.Move)
        {
            var pad = Gamepad(e.Device!);
            pad.Axes[0] = e.GetAxisValue(Axis.X);
            pad.Axes[1] = e.GetAxisValue(Axis.Y);
            pad.Axes[2] = e.GetAxisValue(Axis.Z);
            pad.Axes[3] = e.GetAxisValue(Axis.Rz);
            // Triggers: Android reports [0, 1]; GLFW's standard layout uses [-1, 1].
            pad.Axes[4] = Math.Max(e.GetAxisValue(Axis.Ltrigger), e.GetAxisValue(Axis.Brake)) * 2 - 1;
            pad.Axes[5] = Math.Max(e.GetAxisValue(Axis.Rtrigger), e.GetAxisValue(Axis.Gas)) * 2 - 1;
            // A hat reports the d-pad on many controllers.
            var hatX = e.GetAxisValue(Axis.HatX);
            var hatY = e.GetAxisValue(Axis.HatY);
            pad.Buttons[11] = (byte)(hatY < -.5f ? 1 : 0);
            pad.Buttons[12] = (byte)(hatX > .5f ? 1 : 0);
            pad.Buttons[13] = (byte)(hatY > .5f ? 1 : 0);
            pad.Buttons[14] = (byte)(hatX < -.5f ? 1 : 0);
            pad.Publish();
            return true;
        }
        return base.DispatchGenericMotionEvent(e);
    }

    // ---- Keys ----

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e == null)
            return base.DispatchKeyEvent(e);
        // Volume and power stay with the system.
        if (e.KeyCode is Keycode.VolumeUp or Keycode.VolumeDown or Keycode.VolumeMute or Keycode.Power)
            return base.DispatchKeyEvent(e);
        var down = e.Action == KeyEventActions.Down;
        if (AndroidInputMapping.IsGamepad(e.Device) && AndroidInputMapping.GamepadButton(e.KeyCode) is >= 0 and var button)
        {
            var pad = Gamepad(e.Device!);
            pad.Buttons[button] = (byte)(down ? 1 : 0);
            pad.Publish();
            return true;
        }
#pragma warning disable CA1422 // Older keyboards still deliver committed text this way.
        if (e.Action == KeyEventActions.Multiple && e.Characters is { } text)
#pragma warning restore CA1422
        {
            foreach (var rune in text.EnumerateRunes())
                AndroidPlatform.PushChar((uint)rune.Value, 0);
            return true;
        }
        var key = AndroidInputMapping.Key(e.KeyCode);
        var mods = AndroidInputMapping.Mods(e.MetaState);
        var action = !down ? AndroidPlatform.Release : e.RepeatCount > 0 ? AndroidPlatform.Repeat : AndroidPlatform.Press;
        AndroidPlatform.PushKey(key, (int)e.ScanCode, action, mods);
        if (down && e.UnicodeChar is var unicode and > 0 && !char.IsControl((char)unicode))
            AndroidPlatform.PushChar((uint)unicode, mods);
        return key >= 0 || base.DispatchKeyEvent(e);
    }

    private GamepadState Gamepad(InputDevice device)
    {
        if (!gamepads.TryGetValue(device.Id, out var pad))
        {
            var joystick = 0;
            while (gamepads.Values.Any(other => other.Joystick == joystick))
                joystick++;
            pad = new GamepadState(joystick, device.Name ?? "Gamepad");
            gamepads.Add(device.Id, pad);
        }
        return pad;
    }

    private sealed class GamepadState(int joystick, string name)
    {
        public int Joystick => joystick;
        public readonly byte[] Buttons = new byte[15];
        public readonly float[] Axes = [0, 0, 0, 0, -1, -1];

        public unsafe void Publish()
        {
            fixed (byte* buttons = Buttons)
            fixed (float* axes = Axes)
                AndroidPlatform.SetGamepad(joystick, 1, name, buttons, axes);
        }

        public unsafe void Disconnect()
        {
            fixed (byte* buttons = Buttons)
            fixed (float* axes = Axes)
                AndroidPlatform.SetGamepad(joystick, 0, null, buttons, axes);
        }
    }
}
