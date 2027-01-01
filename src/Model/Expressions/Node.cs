namespace Slipway.Model.Expressions;

/// <summary>A part of an expression.</summary>
/// <param name="At">Where it is in the text, from 0: where a value begins, or where an operator stands.</param>
internal abstract record Node(int At);

internal sealed record TextNode(int At, string Value) : Node(At);

internal sealed record WholeNode(int At, long Value) : Node(At);

/// <summary>What a field has that is empty.</summary>
internal sealed record NothingNode(int At) : Node(At);

/// <summary>The value of a field of the record.</summary>
internal sealed record FieldNode(int At, string Name) : Node(At);

/// <summary>The value of a field of another record, which a field of this one refers to.</summary>
/// <param name="NameAt">Where the name of the field of the other record begins.</param>
internal sealed record ThroughNode(int At, Through Through, int NameAt) : Node(At);

/// <summary>What a function gives.</summary>
internal sealed record CallNode(int At, string Name, IReadOnlyList<Node> Given) : Node(At);

internal sealed record NotNode(int At, Node Operand) : Node(At);

internal sealed record PairNode(int At, Operator Operator, Node Left, Node Right) : Node(At);

internal enum Operator
{
    Or,
    And,
    Same,
    Other,
    Plus,
    Minus,
}
