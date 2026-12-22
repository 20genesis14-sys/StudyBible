using System;
using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>One entry of a read-aloud queue: the verse number and the text handed to the synthesizer.</summary>
public sealed record TtsLine(ushort Verse, string Text);

/// <summary>
/// Chapter read-aloud script (Stage 4 M5): the queue of verses the reader speaks, built the
/// way the Flutter reader builds it — plain verse texts without notes, references or section
/// headings (lib/reader/chapter_renderer.dart _plainVerses), one entry per verse that has text.
/// Russian lines get the pronunciation substitutions of <see cref="PronounceDict"/> and the
/// dictionary stress marks of <see cref="IAccentor"/>; the displayed verse never changes.
/// </summary>
public static class TtsScript
{
    /// <summary>Voice backend id of the platform synthesizer (the Flutter VoiceBackend id "system").</summary>
    public const string SystemBackendId = "system";

    /// <summary>Voice backend id of the neural voice of the Flutter reader; the .NET port has
    /// no neural backend yet, so nothing returns it — the tag stays for parity of the label.</summary>
    public const string NeuralBackendId = "neural";

    /// <summary>
    /// BCP 47 language tag of the speech engine for a module language, the full table of the
    /// Flutter reader (lib/reader/reader_controller.dart _ttsLang): Hebrew and Aramaic modules
    /// read with a Hebrew voice, Greek originals with a Greek voice, English with en-US and
    /// everything else (Russian and unknown codes) with ru-RU.
    /// </summary>
    public static string LanguageTag(string? moduleLanguage) => moduleLanguage switch
    {
        "he" or "hbo" or "arc" => "he-IL",
        "grc" or "el" => "el-GR",
        "en" => "en-US",
        _ => "ru-RU",
    };

    /// <summary>Whether the synthesizer gets the accented text of this module language.</summary>
    public static bool IsAccented(string? moduleLanguage) =>
        LanguageTag(moduleLanguage).StartsWith("ru", StringComparison.Ordinal);

    /// <summary>
    /// Queue of the chapter for speaking. <paramref name="accentor"/> and
    /// <paramref name="dictionary"/> are applied to an accented language only; both are
    /// optional so a caller without the voice assets still gets the plain verse texts.
    /// </summary>
    public static List<TtsLine> FromChapter(Chapter chapter, string? moduleLanguage = null,
        IAccentor? accentor = null, PronounceDict? dictionary = null, bool accent = true)
    {
        var lines = new List<TtsLine>();
        if (chapter is null)
        {
            return lines;
        }
        bool accented = accent && IsAccented(moduleLanguage);
        foreach (var (number, text) in chapter.VerseTexts())
        {
            // The superscription (verse 0) and empty verses are not read: the Flutter
            // _plainVerses skips the superscription block and never queues a verse without text.
            if (number == 0 || text.Length == 0)
            {
                continue;
            }
            string speech = text;
            if (accented)
            {
                if (dictionary is not null)
                {
                    speech = dictionary.Apply(speech);
                }
                if (accentor is not null)
                {
                    speech = accentor.AccentText(speech);
                }
            }
            lines.Add(new TtsLine(number, speech));
        }
        return lines;
    }

    /// <summary>Speech rate of a stored voice setting, clamped to the reader range.</summary>
    public static double ClampRate(double rate)
    {
        if (double.IsNaN(rate) || double.IsInfinity(rate))
        {
            return TtsVoiceDefaults.Rate;
        }
        return Math.Clamp(rate, TtsVoiceDefaults.MinRate, TtsVoiceDefaults.MaxRate);
    }

    /// <summary>Speech rate of the Android synthesizer: the stored multiplier over 0.45
    /// (lib/voice/voice_system.dart setSpeechRate), inside the engine range 0.1–1.0.</summary>
    public static double EngineRate(double rate) =>
        Math.Clamp(0.45 * ClampRate(rate), 0.1, 1.0);

    /// <summary>Characters per second the Russian system voice speaks at the engine rate 1.0
    /// (the PKJ110 voice speaks about 10 characters a second at 0.45).</summary>
    public const double CharsPerSecondPerRate = 22.2;

    /// <summary>The watchdog never gives a phrase less than this.</summary>
    public const int MinimumUtteranceTimeoutMs = 60000;

    /// <summary>The watchdog never waits longer than this.</summary>
    public const int MaximumUtteranceTimeoutMs = 600000;

    /// <summary>
    /// Longest a phrase may stay without any progress callback before the voice counts it as
    /// rejected (the Flutter SystemVoiceBackend has no such limit; this is the guard against an
    /// engine that never answers). A phrase of <paramref name="chars"/> characters is expected
    /// to sound <c>chars / (22.2 × EngineRate(rate))</c> seconds — the Est. 8:9 verse of 391
    /// characters takes 39 s at rate 1.0 and 65 s at rate 0.6 — so the limit is three times that
    /// expectation, never under a minute and never over ten minutes.
    /// </summary>
    public static int UtteranceTimeoutMs(int chars, double rate)
    {
        double charsPerSecond = CharsPerSecondPerRate * EngineRate(rate);
        double expected = Math.Max(0, chars) / charsPerSecond;
        double ms = expected * 3.0 * 1000.0;
        return (int)Math.Min(MaximumUtteranceTimeoutMs, Math.Max(MinimumUtteranceTimeoutMs, Math.Ceiling(ms)));
    }
}

/// <summary>Shared bounds of the read-aloud voice settings (oracle state.dart voiceRate).</summary>
public static class TtsVoiceDefaults
{
    public const double MinRate = 0.6;
    public const double MaxRate = 1.6;
    public const double Rate = 1.0;
}
