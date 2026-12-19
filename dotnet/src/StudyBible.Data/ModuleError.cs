using System;

namespace StudyBible.Data;

/// <summary>Module open/read failure category, mirroring Rust ModuleError.</summary>
public enum ModuleErrorKind
{
    Sqlite,
    Io,
    BadFormat,
    UnsupportedFeature,
}

/// <summary>Failure of the defensive module reader (format map: safe opening).</summary>
public sealed class ModuleException : Exception
{
    public ModuleException(ModuleErrorKind kind, string message, Exception? inner = null)
        : base(message, inner) => Kind = kind;

    public ModuleErrorKind Kind { get; }

    public static ModuleException BadFormat(string message) => new(ModuleErrorKind.BadFormat, "not a module v1: " + message);

    public static ModuleException Unsupported(string feature) => new(ModuleErrorKind.UnsupportedFeature, "required feature: " + feature);
}
