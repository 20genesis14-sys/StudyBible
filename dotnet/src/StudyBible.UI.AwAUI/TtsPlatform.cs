using System;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Platform side of read-aloud (Stage 4 M5): the port the shell talks to, mirroring the
/// Flutter readAloud session (apps/studybible-flutter/lib/tts_media.dart) — the voice of the
/// system synthesizer plus the media session of the notification and the media buttons.
/// The desktop host keeps the no-engine default: the player then says the engine is missing.
/// </summary>
public interface ITtsPlatform
{
    /// <summary>Create the voice of the system synthesizer; a platform without one returns a
    /// voice that never prepares, so the player shows the missing-engine notice.</summary>
    ITtsVoice CreateVoice();

    /// <summary>Ask for the notification permission where the platform needs it (Android 13+).</summary>
    void EnsurePermission();

    /// <summary>Bind the media buttons of the session: pause, resume, previous, next, stop.</summary>
    void SetCallbacks(Action? onPause, Action? onResume, Action? onPrev, Action? onNext, Action? onStop);

    /// <summary>Publish the reading position to the media session: chapter title, verse queue
    /// position and whether sound plays. The platform renders the verse label of its own
    /// interface language.</summary>
    void UpdateMedia(string title, int index, int total, ushort? verse, bool playing);

    /// <summary>Close the media session: drop the notification and release audio focus.</summary>
    void ClearMedia();
}

/// <summary>Platform without a synthesizer and without a media session (desktop hosts).</summary>
public sealed class NoTtsPlatform : ITtsPlatform
{
    public ITtsVoice CreateVoice() => new UnavailableTtsVoice();

    public void EnsurePermission()
    {
    }

    public void SetCallbacks(Action? onPause, Action? onResume, Action? onPrev, Action? onNext, Action? onStop)
    {
    }

    public void UpdateMedia(string title, int index, int total, ushort? verse, bool playing)
    {
    }

    public void ClearMedia()
    {
    }
}

/// <summary>
/// The one read-aloud platform and the voice preferences of the shell (Stage 4 M5). The host
/// sets it once at start (the Android host wires the TextToSpeech service, ReaderSession
/// mirrors the stored voice settings); everything else keeps the no-engine default.
/// </summary>
public static class TtsHost
{
    public static ITtsPlatform Platform { get; set; } = new NoTtsPlatform();

    /// <summary>Stored voice settings: engine id ("auto" | "system") and the rate multiplier.</summary>
    public static Func<(string Engine, double Rate)> Preferences { get; set; } =
        static () => (ReaderSettings.VoiceEngineAuto, TtsVoiceDefaults.Rate);

    /// <summary>Dictionary accentuator of the speech text; null — plain verse text.</summary>
    public static Func<IAccentor?> Accentor { get; set; } = static () => null;

    /// <summary>Pronunciation dictionary of the speech text; null — no substitutions.</summary>
    public static Func<PronounceDict?> Dictionary { get; set; } = static () => null;
}
