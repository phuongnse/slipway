namespace Slipway.Model;

/// <summary>Something in an application that has to change before it can run.</summary>
/// <param name="File">The file in the folder of the application, or nothing when the folder itself is the problem.</param>
/// <param name="Place">A JSON Pointer into the file, or nothing when the problem is with all of it.</param>
public sealed record Problem(ProblemCode Code, string File, string Place, string Message)
{
    public override string ToString() => File.Length == 0 ? Message : $"{$"{File} {Place}".TrimEnd()}: {Message}";
}

public enum ProblemCode
{
    /// <summary>It is not there, and has to be.</summary>
    Missing,

    /// <summary>It is there, and nothing knows it.</summary>
    Unknown,

    /// <summary>It is not JSON.</summary>
    Json,

    /// <summary>The value is of another kind than the one that belongs there, or not one of those that do.</summary>
    Value,

    /// <summary>It is there twice.</summary>
    Twice,
}
