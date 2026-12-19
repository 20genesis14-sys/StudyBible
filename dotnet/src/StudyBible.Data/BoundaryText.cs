using System;
using System.Text;

namespace StudyBible.Data;

/// <summary>
/// UTF-8 → UTF-16 boundary of module data. Slicing always happens on the raw UTF-8
/// byte arrays first; conversion to string is strict (invalid UTF-8 is BadFormat).
/// NFC composition is applied only after decoding, so it can never move a stored
/// (start,len) byte offset.
/// </summary>
internal static class BoundaryText
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string FromUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes).Normalize(NormalizationForm.FormC);
        }
        catch (DecoderFallbackException)
        {
            throw ModuleException.BadFormat("invalid UTF-8 text");
        }
    }
}
