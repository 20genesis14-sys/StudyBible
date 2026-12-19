using System.Text;

namespace StudyBible.Core;

/// <summary>
/// Speech port (ADR 0010): the core prepares text, the synthesizer is a platform
/// adapter. Only Russian and English are read; ancient languages are not spoken.
/// </summary>
public interface ISpeechEngine
{
    /// <summary>Speak the text; <paramref name="interrupt"/> cuts off the current utterance.</summary>
    void Say(string text, bool interrupt);

    /// <summary>Whether speech is in progress.</summary>
    bool Speaking { get; }

    /// <summary>Cut off speech.</summary>
    void Stop();
}

public static class Speech
{
    /// <summary>
    /// Connected text for speaking: chapter verses in range [lo, hi] without
    /// notes, references and section headings. The superscription (verse 0) is
    /// included when <paramref name="lo"/> = 0.
    /// </summary>
    public static string Speakable(Chapter ch, ushort lo, ushort hi)
    {
        var outSb = new StringBuilder();
        foreach (var (n, t) in ch.VerseTexts())
        {
            if (n >= lo && n <= hi)
            {
                if (outSb.Length > 0 && outSb[^1] != ' ' && t.Length > 0)
                {
                    outSb.Append(' ');
                }
                outSb.Append(t);
            }
        }
        return TextTools.CollapseSpaces(outSb.ToString());
    }
}
