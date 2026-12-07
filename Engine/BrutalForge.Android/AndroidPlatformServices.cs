using Android.App;
using Android.Content;
using Android.Provider;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Webkit;
using BrutalForge.Runtime.Platform;

namespace BrutalForge.Android;

/// <summary>
/// Android implementations of the engine's platform services: the on-screen keyboard (<see cref="SoftKeyboard"/>), links
/// (<see cref="ExternalLinks"/>) and file picking (<see cref="FilePicker"/>). The activity installs them once per process.
/// </summary>
internal static class AndroidPlatformServices
{
    private const int PickFilesRequest = 0x4246;
    private static bool installed;
    private static TaskCompletionSource<IReadOnlyList<string>>? picking;

    public static void Install()
    {
        if (installed) return;
        installed = true;
        SoftKeyboard.Changed += wanted =>
        {
            global::Android.Util.Log.Info("BrutalForge", $"on-screen keyboard wanted: {wanted}");
            OnUi(activity => activity.SetKeyboardVisible(wanted));
        };
        ExternalLinks.Handler = OpenLink;
        FilePicker.Handler = PickFiles;
        ProblemReports.Handler = (title, details) => OnUi(activity => activity.ShowProblem(title, details));
        BrutalForge.Runtime.Accessibility.Narrator.Backend = new AndroidSpeech();
    }

    private static void OnUi(Action<BrutalForgeActivity> action)
    {
        if (BrutalForgeActivity.Current is BrutalForgeActivity activity)
            activity.RunOnUiThread(() => action(activity));
    }

    private static bool OpenLink(string url)
    {
        if (BrutalForgeActivity.Current is not { } activity) return false;
        var uri = global::Android.Net.Uri.Parse(url);
        // mailto: opens an email app with the message filled in; anything else opens in the browser or matching app.
        var intent = new Intent(url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? Intent.ActionSendto : Intent.ActionView, uri);
        intent.AddFlags(ActivityFlags.NewTask);
        try
        {
            activity.StartActivity(intent);
            return true;
        }
        catch (ActivityNotFoundException) { return false; }
    }

    private static Task<IReadOnlyList<string>> PickFiles(FilePickRequest request)
    {
        if (BrutalForgeActivity.Current is not { } activity)
            return Task.FromException<IReadOnlyList<string>>(new InvalidOperationException("The game has no Android activity."));
        picking?.TrySetResult([]);
        var done = picking = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Text files often have no exact type on Android (a .log is rarely text/plain), so any text type is offered.
        var types = request.Extensions.Select(extension => MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension.TrimStart('.').ToLowerInvariant()))
            .OfType<string>().Select(type => type.StartsWith("text/", StringComparison.Ordinal) ? "text/*" : type).Distinct().ToArray();
        activity.RunOnUiThread(() =>
        {
            try
            {
                // The system document picker: device storage, Downloads, Drive and other providers.
                var intent = new Intent(Intent.ActionOpenDocument);
                intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType(types.Length == 1 ? types[0] : "*/*");
                if (types.Length > 1) intent.PutExtra(Intent.ExtraMimeTypes, types);
                intent.PutExtra(Intent.ExtraAllowMultiple, request.Multiple);
                activity.StartActivityForResult(intent, PickFilesRequest);
            }
            catch (Exception error) { done.TrySetException(error); }
        });
        return done.Task;
    }

    /// <summary>Called by the activity with every activity result; returns true when it was a file pick.</summary>
    public static bool OnActivityResult(Activity activity, int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode != PickFilesRequest) return false;
        var done = picking;
        picking = null;
        if (done == null) return true;
        if (resultCode != Result.Ok || data == null)
        {
            done.TrySetResult([]);
            return true;
        }
        var uris = new List<global::Android.Net.Uri>();
        if (data.ClipData is { } clip)
            for (var i = 0; i < clip.ItemCount; i++)
                if (clip.GetItemAt(i)?.Uri is { } item) uris.Add(item);
        if (uris.Count == 0 && data.Data is { } single) uris.Add(single);
        // Copy off the UI thread: providers such as Drive may download the file first.
        _ = Task.Run(() =>
        {
            try { done.TrySetResult(uris.Select(uri => CopyToCache(activity, uri)).ToArray()); }
            catch (Exception error) { done.TrySetException(error); }
        });
        return true;
    }

    // Picked documents are content:// URIs; the engine works with paths, so each is copied into the app's cache.
    private static string CopyToCache(Activity activity, global::Android.Net.Uri uri)
    {
        var resolver = activity.ContentResolver ?? throw new IOException("No content resolver.");
        var name = "picked-file";
        using (var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
            if (cursor != null && cursor.MoveToFirst() && !cursor.IsNull(0))
                name = cursor.GetString(0) ?? name;
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        var folder = Path.Combine(activity.CacheDir!.AbsolutePath, "picked", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name.Length > 0 ? name : "picked-file");
        using var input = resolver.OpenInputStream(uri) ?? throw new IOException("Could not open " + uri);
        using var output = File.Create(path);
        input.CopyTo(output);
        return path;
    }
}

/// <summary>
/// The game's surface, also a text editor so the on-screen keyboard can type into the game's text fields. Typed text
/// arrives through <see cref="GameInputConnection"/> as the same character and key events a hardware keyboard sends.
/// </summary>
internal sealed class GameSurfaceView : SurfaceView
{
    private readonly BrutalForgeActivity activity;

    public GameSurfaceView(BrutalForgeActivity activity) : base(activity) => this.activity = activity;
    private GameSurfaceView(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) => activity = null!;

    public override bool OnCheckIsTextEditor() => SoftKeyboard.Wanted;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? info)
    {
        if (info != null)
        {
            // No suggestions: keyboards then commit each character directly instead of composing whole words.
            info.InputType = InputTypes.ClassText | InputTypes.TextVariationVisiblePassword | InputTypes.TextFlagNoSuggestions;
            info.ImeOptions = (ImeFlags)ImeAction.Done | ImeFlags.NoFullscreen | ImeFlags.NoExtractUi;
        }
        return new GameInputConnection(this, activity);
    }
}

/// <summary>Turns on-screen keyboard input into the game's character and key events.</summary>
internal sealed class GameInputConnection(View view, BrutalForgeActivity activity) : BaseInputConnection(view, false)
{
    private const int KeyEnter = 257, KeyBackspace = 259;
    // Text the keyboard is still composing; it is typed into the game as it changes and replaced when it changes.
    private string composing = "";

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        Replace(text?.ToString() ?? "");
        composing = "";
        return true;
    }

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        Replace(text?.ToString() ?? "");
        return true;
    }

    public override bool FinishComposingText()
    {
        composing = "";
        return true;
    }

    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        for (var i = 0; i < beforeLength; i++) Key(KeyBackspace);
        return true;
    }

    public override bool SendKeyEvent(KeyEvent? e) => e != null && activity.DispatchKeyEvent(e);

    public override bool PerformEditorAction(ImeAction actionCode)
    {
        Key(KeyEnter);
        return true;
    }

    private void Replace(string text)
    {
        var same = 0;
        while (same < composing.Length && same < text.Length && composing[same] == text[same]) same++;
        foreach (var _ in composing[same..].EnumerateRunes()) Key(KeyBackspace);
        foreach (var rune in text[same..].EnumerateRunes())
        {
            if (rune.Value == '\n') Key(KeyEnter);
            else AndroidPlatform.PushChar((uint)rune.Value, 0);
        }
        composing = text;
    }

    private static void Key(int key)
    {
        AndroidPlatform.PushKey(key, 0, AndroidPlatform.Press, 0);
        AndroidPlatform.PushKey(key, 0, AndroidPlatform.Release, 0);
    }
}
