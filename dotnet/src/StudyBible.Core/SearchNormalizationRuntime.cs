using System;
using System.Text;

namespace StudyBible.Core;

/// <summary>
/// Runtime gate for Unicode normalization. In globalization-invariant mode
/// string.Normalize returns the input unchanged, which silently breaks search
/// normalization for Hebrew/Greek/Russian text. Production hosts must run with
/// InvariantGlobalization=false; failing fast is safer than searching wrong text.
/// </summary>
public static class SearchNormalizationRuntime
{
    private static readonly Lazy<bool> ActiveLazy = new(Probe);

    /// <summary>True when the runtime really performs Unicode normalization.</summary>
    public static bool IsActive => ActiveLazy.Value;

    /// <summary>Throw a configuration error when normalization data is unavailable.</summary>
    public static void RequireActive()
    {
        if (!IsActive)
        {
            throw new InvalidOperationException(
                "Unicode normalization requires ICU; run the host with <InvariantGlobalization>false</InvariantGlobalization>.");
        }
    }

    private static bool Probe() =>
        "e\u0301".Normalize(NormalizationForm.FormC) == "\u00e9";
}
