using Android.Speech.Tts;
using BrutalForge.Runtime.Accessibility;

namespace BrutalForge.Android;

/// <summary>Menu narration through Android's TextToSpeech voice. Speech requested before the voice is ready is spoken once it is.</summary>
internal sealed class AndroidSpeech : Java.Lang.Object, ISpeechBackend, TextToSpeech.IOnInitListener
{
    private readonly Lock gate = new();
    private TextToSpeech? voice;
    private bool ready;
    private string currentLocale = "";
    private (string Text, string Locale)? pending;

    public void Speak(string text, string locale, bool interrupt)
    {
        lock (gate)
        {
            if (voice == null && global::Android.App.Application.Context is { } context)
                voice = new TextToSpeech(context, this);
            if (!ready)
            {
                pending = (text, locale);
                return;
            }
            SpeakNow(text, locale, interrupt);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            pending = null;
            if (ready)
                voice?.Stop();
        }
    }

    public void OnInit(OperationResult status)
    {
        lock (gate)
        {
            ready = status == OperationResult.Success;
            if (!ready)
            {
                global::Android.Util.Log.Warn("BrutalForge", $"Narration: TextToSpeech failed to start ({status}).");
                return;
            }
            if (pending is { } request)
                SpeakNow(request.Text, request.Locale, true);
            pending = null;
        }
    }

    private void SpeakNow(string text, string locale, bool interrupt)
    {
        if (voice == null)
            return;
        if (locale != currentLocale)
        {
            currentLocale = locale;
            voice.SetLanguage(Java.Util.Locale.ForLanguageTag(locale));
        }
        voice.Speak(text, interrupt ? QueueMode.Flush : QueueMode.Add, null, "brutalforge-narration");
    }
}
