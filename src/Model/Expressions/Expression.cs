namespace Slipway.Model.Expressions;

/// <summary>
/// What a file says about a record in words that can be answered, such as <c>status == 'submitted'</c>. It names fields of
/// the record, texts, whole numbers and <c>currentUser()</c>, compares two with == or != and joins that with and, or, not and ( ).
/// It can only read, and always comes to an end. One that could go wrong with some record is refused when the file is read.
/// </summary>
public sealed class Expression
{
    private readonly Node _root;

    private Expression(Node root) => _root = root;

    /// <param name="fields">Those that it can name.</param>
    /// <exception cref="ExpressionException">It is no condition.</exception>
    public static Expression Condition(string text, IReadOnlyList<Field> fields)
    {
        var root = Parser.Parse(text);
        new Checker(fields).MustBeCondition(root);
        return new Expression(root);
    }

    /// <param name="fields">Those that it can name.</param>
    /// <param name="to">The field that is to get the value.</param>
    /// <exception cref="ExpressionException">It is no value for that field.</exception>
    public static Expression Value(string text, IReadOnlyList<Field> fields, Field to)
    {
        var root = Parser.Parse(text);
        new Checker(fields).MustFit(root, to);
        return new Expression(root);
    }

    /// <summary>Answers a condition.</summary>
    /// <param name="values">What the record has in each field: a text, a long, the id of a record or of a person, or null for nothing.</param>
    /// <param name="person">Who is asking.</param>
    public bool IsTrue(IReadOnlyDictionary<string, object?> values, Guid person) => (bool)ValueOf(values, person)!;

    /// <param name="values">As for a condition.</param>
    /// <param name="person">Who is asking.</param>
    /// <returns>A value as those of the record are.</returns>
    public object? ValueOf(IReadOnlyDictionary<string, object?> values, Guid person)
    {
        return Of(_root);

        object? Of(Node node) => node switch
        {
            TextNode text => text.Value,
            WholeNode whole => whole.Value,
            FieldNode field => values[field.Name],
            CallNode => person,
            NotNode not => !Is(not.Operand),
            PairNode { Operator: Operator.And } pair => Is(pair.Left) && Is(pair.Right),
            PairNode { Operator: Operator.Or } pair => Is(pair.Left) || Is(pair.Right),

            // Nothing is the same as nothing, and something else than every value.
            PairNode { Operator: Operator.Same } pair => Equals(Of(pair.Left), Of(pair.Right)),
            PairNode { Operator: Operator.Other } pair => !Equals(Of(pair.Left), Of(pair.Right)),
            _ => throw new InvalidOperationException($"Nothing says the value of {node}."),
        };

        bool Is(Node node) => (bool)Of(node)!;
    }
}

/// <summary>Something in an expression is wrong.</summary>
/// <param name="at">Where in the text, from 0.</param>
public sealed class ExpressionException(int at, string message, ProblemCode code = ProblemCode.Value) : Exception(message)
{
    public int At => at;

    public ProblemCode Code => code;
}
