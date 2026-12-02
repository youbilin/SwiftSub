namespace SwiftSub.Native.Models;

public enum EngineErrorKind
{
    Validation,
    ExternalFileConflict,
    DraftCorrupted,
    ReferenceConflict,
    Network,
    Storage,
    Server,
    Platform,
    Busy,
    NotFound,
    Internal,
}

/// <summary>
/// Clean public exception surfaced by <see cref="IEngineClient"/> implementations,
/// decoupling ViewModels from UniFFI's internal generated exception hierarchy.
/// </summary>
public sealed class SwiftSubEngineException : Exception
{
    public EngineErrorKind Kind { get; }
    public string? Field { get; }
    public uint? Line { get; }
    public string? ConfigId { get; }
    public string? ConfigName { get; }
    public ushort? StatusCode { get; }
    public IReadOnlyList<string> ReferencedBy { get; }

    public SwiftSubEngineException(
        EngineErrorKind kind,
        string message,
        string? field = null,
        uint? line = null,
        string? configId = null,
        string? configName = null,
        ushort? statusCode = null,
        IReadOnlyList<string>? referencedBy = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        Field = field;
        Line = line;
        ConfigId = configId;
        ConfigName = configName;
        StatusCode = statusCode;
        ReferencedBy = referencedBy ?? [];
    }
}
