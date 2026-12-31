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

    /// <summary>Some values are wrong.</summary>
    Values,
}

public sealed record FieldProblem(string Field, FieldProblemCode Code);

public enum FieldProblemCode
{
    /// <summary>The entity has no such field, or Slipway itself gives its values.</summary>
    Unknown,

    /// <summary>Nothing was entered, and something has to be.</summary>
    Missing,

    /// <summary>It has characters that no text can hold.</summary>
    NotText,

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
}
