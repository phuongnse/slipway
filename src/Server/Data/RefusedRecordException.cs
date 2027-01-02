namespace Slipway.Server.Data;

/// <summary>Something was not done with a record. Nothing was changed.</summary>
public sealed class RefusedRecordException(Refusal refusal, IReadOnlyList<FieldProblem> problems)
    : Exception($"{refusal}{string.Concat(problems.Select(problem => $" {problem.Field}: {problem.Code}"))}")
{
    public Refusal Refusal => refusal;

    /// <summary>What is wrong with which field, when it is the values.</summary>
    public IReadOnlyList<FieldProblem> Problems => problems;
}

public enum Refusal
{
    /// <summary>No role of the person allows it.</summary>
    NotAllowed,

    /// <summary>There is no such record.</summary>
    NotFound,

    /// <summary>Somebody else changed the record after the person saw it.</summary>
    Changed,

    /// <summary>The record is not ready for this, or not any more.</summary>
    NotNow,

    /// <summary>Some values are wrong.</summary>
    Values,

    /// <summary>The application has a newer release than the one of which this comes.</summary>
    NewRelease,
}

/// <param name="Field">The field, or the name of the rows when it is all of them. Of a row that is not there it is "id".</param>
/// <param name="Row">The row that has the field, or null when the record itself has it.</param>
public sealed record FieldProblem(string Field, FieldProblemCode Code, RowPlace? Row = null);

/// <param name="Of">The name of the rows.</param>
/// <param name="Index">Which of those that were entered, from 0.</param>
public sealed record RowPlace(string Of, int Index);

public enum FieldProblemCode
{
    /// <summary>The record has no such field, rows or row, or Slipway itself gives the values.</summary>
    Unknown,

    /// <summary>Nothing was entered, and something has to be.</summary>
    Missing,

    /// <summary>It has characters that no text can hold.</summary>
    NotText,

    /// <summary>It has more than one line, and the field has one.</summary>
    TooManyLines,

    TooLong,

    /// <summary>It is no whole number, written in digits.</summary>
    NotInteger,

    /// <summary>It is a whole number that is too small or too large.</summary>
    OutOfRange,

    /// <summary>It is none of the choices.</summary>
    NotAChoice,

    /// <summary>It refers to a record that is not there.</summary>
    NotARecord,

    /// <summary>Another record has the same.</summary>
    Taken,

    /// <summary>Another row of the record has the same.</summary>
    Repeated,

    /// <summary>These are more rows than a record can have.</summary>
    TooMany,
}
