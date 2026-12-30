namespace Slipway.Model;

/// <summary>Something in an application that has to change before it can run.</summary>
/// <param name="File">
/// The file in the folder of the application that the problem is about. It may be one that is gone, when the database
/// still has what it described. Nothing when the problem is about no file, such as a folder or a database that cannot be opened.
/// </param>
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

    /// <summary>It cannot be read: it is not JSON, not UTF-8, or names a character that no text can hold.</summary>
    Json,

    /// <summary>The value is of another kind than the one that belongs there, or not one of those that do.</summary>
    Value,

    /// <summary>It is there twice.</summary>
    Twice,

    /// <summary>What the database holds does not fit it, or the database cannot be used.</summary>
    Database,
}
