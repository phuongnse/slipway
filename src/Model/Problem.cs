namespace Slipway.Model;

/// <summary>Something in an application that has to change before it can run.</summary>
/// <param name="File">
/// The file in the folder of the application that the problem is about. It may be one that is gone, when the database
/// still has what it described. Nothing when the problem is about no file, such as a folder or a database that cannot be opened.
/// </param>
/// <param name="Place">A JSON Pointer into the file, or nothing when the problem is with all of it.</param>
public sealed record Problem(ProblemCode Code, string File, string Place, string Message)
{
    /// <summary>What it is about the records that are there, when they are what stands in the way.</summary>
    public Stuck? Stuck { get; init; }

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

/// <summary>Records that stand in the way of a change. Names are those of the files.</summary>
/// <param name="Rows">The kind of rows, when it is rows of a record and not the record itself.</param>
/// <param name="Field">The field, or null when it is the entity or the rows as a whole.</param>
/// <param name="Count">How many, or null when it is none in particular.</param>
/// <param name="Limit">What the rule allows: the number in it, or the entity that is referred to.</param>
public sealed record Stuck(StuckWhy Why, string Entity, string? Rows, string? Field, long? Count, string? Limit = null);

public enum StuckWhy
{
    /// <summary>What they are or hold is not in the application any more.</summary>
    Gone,

    /// <summary>The field keeps another kind of value now.</summary>
    OtherType,

    Empty,
    TooLong,
    TooManyLines,
    TooSmall,
    TooLarge,
    NotAChoice,
    NotARecord,
    NotAPerson,
    NotUnique,
}
