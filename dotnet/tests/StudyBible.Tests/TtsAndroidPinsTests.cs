using System;
using System.IO;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Pins of the Android TTS adapter (Stage 4 M5): the AppHost.Android project is not part of
/// the solution or of this test assembly, so its two failure modes are checked against the
/// real sources instead of themselves — a phrase the engine rejects at the Speak call has to
/// end the utterance at once (the Flutter SystemVoiceBackend turns r == 0 into a reject) and
/// an utterance without any progress callback has to be given up by the watchdog; every
/// PendingIntent of the media service has to carry FLAG_IMMUTABLE (Android 12+ throws
/// without it and the service dies).
/// </summary>
public class TtsAndroidPinsTests
{
    private static string AndroidSource(string name) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost.Android", name));

    [Fact]
    public void A_rejected_speak_call_ends_the_utterance_and_the_watchdog_gives_up_a_silent_engine()
    {
        string voice = AndroidSource("AndroidTtsVoice.cs");
        Assert.Contains("OperationResult result = engine.Speak(", voice, StringComparison.Ordinal);
        Assert.Contains("if (result != OperationResult.Success)", voice, StringComparison.Ordinal);
        Assert.Contains("WatchUtteranceAsync(done, id, TtsScript.UtteranceTimeoutMs(text.Length, _rate))", voice, StringComparison.Ordinal);
        Assert.Contains("if (done.TrySetResult(false))", voice, StringComparison.Ordinal);
        // The watchdog follows the length of the phrase and the stored rate (the flat 60 s
        // constant was gone after review r4 F1: it cut off the longest verses read slowly).
        Assert.Contains("_rate = TtsScript.ClampRate(rate);", voice, StringComparison.Ordinal);
        Assert.DoesNotContain("private const int UtteranceTimeoutMs", voice, StringComparison.Ordinal);
    }

    [Fact]
    public void The_voice_watchdog_limit_is_derived_from_the_core_formula()
    {
        string voice = AndroidSource("AndroidTtsVoice.cs");
        Assert.Contains("private double _rate = TtsVoiceDefaults.Rate;", voice, StringComparison.Ordinal);
        Assert.Contains("TtsScript.UtteranceTimeoutMs(text.Length, _rate)", voice, StringComparison.Ordinal);
        Assert.Contains("Task.Delay(timeoutMs)", voice, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_pending_intent_of_the_media_service_is_immutable()
    {
        string service = AndroidSource("TtsMediaService.cs");
        int calls = 0;
        int index = 0;
        while ((index = service.IndexOf("PendingIntent.Get", index, StringComparison.Ordinal)) >= 0)
        {
            calls++;
            int end = service.IndexOf(';', index);
            string call = service.Substring(index, end - index);
            Assert.Contains("PendingIntentFlags.Immutable", call, StringComparison.Ordinal);
            index = end;
        }
        Assert.True(calls >= 3, "expected the content, action and media button intents, found " + calls);
    }

    [Fact]
    public void The_permission_hook_never_opens_a_request_dialog()
    {
        string platform = AndroidSource("AndroidTtsPlatform.cs");
        Assert.DoesNotContain("RequestPermissions(", platform, StringComparison.Ordinal);
        Assert.Contains("CheckSelfPermission(", platform, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }
}
