namespace Slipway.Model.Expressions;

/// <summary>A part of an expression.</summary>
/// <param name="At">Where it is in the text, from 0: where a value begins, or where an operator stands.</param>
internal abstract record Node(int At);

internal sealed record TextNode(int At, string Value) : Node(At);

internal sealed record WholeNode(int At, long Value) : Node(At);

/// <summary>The value of a field of the record.</summary>
internal sealed record FieldNode(int At, string Name) : Node(At);

/// <summary>What a function gives. None takes anything yet.</summary>
internal sealed record CallNode(int At, string Name) : Node(At);

internal sealed record NotNode(int At, Node Operand) : Node(At);

internal sealed record PairNode(int At, Operator Operator, Node Left, Node Right) : Node(At);

internal enum Operator
{
    Or,
    And,
    Same,
    Other,
}
