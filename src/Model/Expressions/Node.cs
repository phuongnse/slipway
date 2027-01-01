namespace Slipway.Model.Expressions;

/// <summary>A part of an expression.</summary>
/// <param name="At">Where it is in the text, from 0: where a value begins, or where an operator stands.</param>
public abstract record Node(int At);

public sealed record TextNode(int At, string Value) : Node(At);

public sealed record WholeNode(int At, long Value) : Node(At);

/// <summary>What a field has that is empty.</summary>
public sealed record NothingNode(int At) : Node(At);

/// <summary>The value of a field of the record.</summary>
public sealed record FieldNode(int At, string Name) : Node(At);

/// <summary>The value of a field of another record, which a field of this one refers to.</summary>
/// <param name="NameAt">Where the name of the field of the other record begins.</param>
public sealed record ThroughNode(int At, Through Through, int NameAt) : Node(At);

/// <summary>What a function gives.</summary>
public sealed record CallNode(int At, string Name, IReadOnlyList<Node> Given) : Node(At);

public sealed record NotNode(int At, Node Operand) : Node(At);

public sealed record PairNode(int At, Joining Joining, Node Left, Node Right) : Node(At);

public enum Joining
{
    Or,
    And,
    Same,
    Other,
    Plus,
    Minus,
}
