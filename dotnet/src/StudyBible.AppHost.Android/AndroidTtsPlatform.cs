using System;
using Android.App;
using Android.Content;
using Android.OS;
using StudyBible.Core;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost.Android;

/// <summary>
/// Read-aloud platform of the Android host (Stage 4 M5): the system TextToSpeech voice plus
/// the foreground media session service. Started from <see cref="MainActivity"/>; everything
/// the shell asks for — the voice, the media state of the queue, the media button calls —
/// arrives here and is forwarded to the Core queue through <see cref="TtsHost"/>.
/// </summary>
internal sealed class AndroidTtsPlatform : ITtsPlatform
{
    private static Action? s_onPause;
    private static Action? s_onResume;
    private static Action? s_onPrev;
    private static Action? s_onNext;
    private static Action? s_onStop;
    private static string s_title = string.Empty;
    private static string s_subtitle = string.Empty;
    private static int s_index;
    private static int s_total;
    private static bool s_playing;
    private static bool s_active;

    private readonly Activity _activity;
    private readonly Handler _main;

    public AndroidTtsPlatform(Activity activity)
    {
        _activity = activity;
        _main = new Handler(Looper.MainLooper!);
    }

    internal static bool MediaActive => s_active;

    internal static string MediaTitle => s_title;

    internal static string MediaSubtitle => s_subtitle;

    internal static int MediaIndex => s_index;

    internal static int MediaTotal => s_total;

    internal static bool MediaPlaying => s_playing;

    public ITtsVoice CreateVoice() => new AndroidTtsVoice(_activity);

    public void EnsurePermission()
    {
        // The shell never blocks the reading on the notification permission and opens no
        // request dialog: the foreground-service media notification shows with
        // POST_NOTIFICATIONS denied (PKJ110, 2026-12-22), so this only records the current
        // state in the log. How to ask the user stays open (docs/OPEN-QUESTIONS.md 117).
        Post(() =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                return;
            }
            try
            {
                global::Android.Content.PM.Permission state = _activity.CheckSelfPermission(
                    global::Android.Manifest.Permission.PostNotifications);
                global::Android.Util.Log.Info("StudyBibleTts", "notification permission " + state);
            }
            catch (Exception)
            {
            }
        });
    }

    public void SetCallbacks(Action? onPause, Action? onResume, Action? onPrev, Action? onNext, Action? onStop)
    {
        s_onPause = onPause;
        s_onResume = onResume;
        s_onPrev = onPrev;
        s_onNext = onNext;
        s_onStop = onStop;
    }

    public void UpdateMedia(string title, int index, int total, ushort? verse, bool playing)
    {
        s_title = title ?? string.Empty;
        s_subtitle = verse is { } v
            ? Localization.Tr("стих ", "verse ") + v.ToString(global::System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
        s_index = index;
        s_total = total;
        s_playing = playing;
        s_active = true;
        Post(() =>
        {
            try
            {
                TtsMediaService? service = TtsMediaService.Instance;
                if (service is null)
                {
                    var intent = new Intent(_activity, typeof(TtsMediaService));
                    intent.SetAction(TtsMediaService.ActionStart);
                    _activity.StartForegroundService(intent);
                    return;
                }
                service.UpdateMedia(s_title, s_subtitle, s_index, s_total, s_playing);
            }
            catch (Exception)
            {
            }
        });
    }

    public void ClearMedia()
    {
        s_active = false;
        s_playing = false;
        Post(() =>
        {
            try
            {
                TtsMediaService? service = TtsMediaService.Instance;
                if (service is not null)
                {
                    service.ClearMedia();
                    return;
                }
                var intent = new Intent(_activity, typeof(TtsMediaService));
                intent.SetAction(TtsMediaService.ActionStop);
                _activity.StartService(intent);
            }
            catch (Exception)
            {
            }
        });
    }

    /// <summary>Media button of the notification or the headset: run the queue transition.</summary>
    internal static void Dispatch(string action)
    {
        global::Android.Util.Log.Info("StudyBibleTts", "dispatch " + action);
        try
        {
            switch (action)
            {
                case TtsMediaService.ActionPlay:
                    s_onResume?.Invoke();
                    break;
                case TtsMediaService.ActionPause:
                    s_onPause?.Invoke();
                    break;
                case TtsMediaService.ActionPrev:
                    s_onPrev?.Invoke();
                    break;
                case TtsMediaService.ActionNext:
                    s_onNext?.Invoke();
                    break;
                case TtsMediaService.ActionStop:
                    s_onStop?.Invoke();
                    break;
            }
        }
        catch (Exception)
        {
        }
    }

    private void Post(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper)
        {
            action();
            return;
        }
        _main.Post(action);
    }
}
