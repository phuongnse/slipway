namespace Slipway.Model.Expressions;

/// <summary>
/// What a file says about a record in words that can be answered, such as <c>status == 'submitted'</c>. It names fields of
/// the record, texts, whole numbers, <c>null</c> for nothing and <c>currentUser()</c>, compares two with == or != and joins
/// that with and, or, not and ( ). Whole numbers can be added with + and -. One that gives a value to write can also name
/// <c>today()</c>, <c>addDays(today(), 30)</c>, <c>currentRecord()</c>, and fields of a record that this one refers to, such
/// as <c>company.name</c>. It can only read, and always comes to an end. One that could go wrong with some record is refused
/// when the file is read. Only a step that counts on from a date which it wrote itself could still leave the year 9999,
/// after very many times.
/// </summary>
public sealed class Expression
{
    /// <summary>What calls whoever is asking.</summary>
    public const string CurrentUser = Checker.CurrentUser;

    private Expression(Node root)
    {
        Root = root;
        Named = [.. In(root).OfType<ThroughNode>().Select(node => node.Through).Distinct()];
    }

    /// <summary>All of it, for whoever answers it in another way than here. What it means has to be the same there.</summary>
    public Node Root { get; }

    /// <summary>What it names of other records. Whoever asks for its value has to find these first.</summary>
    public IReadOnlyList<Through> Named { get; }

    /// <summary>Whether the answer can be another one for somebody else.</summary>
    public bool NamesPerson => In(Root).Any(node => node is CallNode { Name: CurrentUser });

    /// <summary>The conditions that all have to be true for this one to be true: those that it joins with and, or itself.</summary>
    public IReadOnlyList<Expression> Parts => Root is PairNode { Joining: Joining.And } pair
        ? [.. new Expression(pair.Left).Parts, .. new Expression(pair.Right).Parts]
        : [this];

    /// <summary>Whether it is the record itself, which is another one each time.</summary>
    public bool IsCurrentRecord => Root is CallNode { Name: Checker.CurrentRecord };

    /// <summary>The field of the record whose value it is as it stands there, or null when it is something else.</summary>
    public string? Field => (Root as FieldNode)?.Name;

    /// <param name="fields">Those that it can name.</param>
    /// <exception cref="ExpressionException">It is no condition.</exception>
    public static Expression Condition(string text, IReadOnlyList<Field> fields)
    {
        var root = Parser.Parse(text);
        new Checker(fields).MustBeCondition(root);
        return new Expression(root);
    }

    /// <param name="to">The field that is to get the value.</param>
    /// <exception cref="ExpressionException">It is no value for that field.</exception>
    /// <exception cref="UnknownEntityException">It names a field of an entity of which nothing is known.</exception>
    public static Expression Value(string text, Names names, Field to)
    {
        var root = Parser.Parse(text);
        new Checker(names.Fields, names).MustFit(root, to);
        return new Expression(root);
    }

    /// <summary>Answers a condition.</summary>
    /// <param name="values">What the record has in each field: a text, a long, a date, the id of a record or of a person, or null for nothing.</param>
    /// <param name="person">Who is asking.</param>
    public bool IsTrue(IReadOnlyDictionary<string, object?> values, Guid person) => (bool)Of(Root, new Situation(values, person))!;

    /// <returns>A value as those of the record are.</returns>
    public object? ValueOf(Situation now) => Of(Root, now);

    private static object? Of(Node node, Situation now)
    {
        return node switch
        {
            TextNode text => text.Value,
            WholeNode whole => whole.Value,
            NothingNode => null,
            FieldNode field => now.Values[field.Name],
            ThroughNode through => now.Others[through.Through],
            CallNode { Name: Checker.CurrentUser } => now.Person,
            CallNode { Name: Checker.CurrentRecord } => now.Record,
            CallNode { Name: Checker.Today } => now.Today,
            CallNode { Name: Checker.AddDays } add => ((DateOnly)Of(add.Given[0], now)!).AddDays((int)Whole(add.Given[1])),
            NotNode not => !Is(not.Operand),
            PairNode { Joining: Joining.And } pair => Is(pair.Left) && Is(pair.Right),
            PairNode { Joining: Joining.Or } pair => Is(pair.Left) || Is(pair.Right),
            PairNode { Joining: Joining.Plus } sum => Whole(sum.Left) + Whole(sum.Right),
            PairNode { Joining: Joining.Minus } sum => Whole(sum.Left) - Whole(sum.Right),

            // Nothing is the same as nothing, and something else than every value.
            PairNode { Joining: Joining.Same } pair => Equals(Of(pair.Left, now), Of(pair.Right, now)),
            PairNode { Joining: Joining.Other } pair => !Equals(Of(pair.Left, now), Of(pair.Right, now)),
            _ => throw new InvalidOperationException($"Nothing says the value of {node}."),
        };

        bool Is(Node part) => (bool)Of(part, now)!;

        long Whole(Node part) => (long)Of(part, now)!;
    }

    /// <returns>A part and all that is in it.</returns>
    private static IEnumerable<Node> In(Node node) => (node switch
    {
        CallNode call => call.Given,
        NotNode not => [not.Operand],
        PairNode pair => [pair.Left, pair.Right],
        _ => (IEnumerable<Node>)[],
    }).SelectMany(In).Prepend(node);
}

/// <summary>A field of another record, which a field of this one refers to.</summary>
/// <param name="Reference">The field of this one.</param>
/// <param name="Field">That of the other.</param>
public readonly record struct Through(string Reference, string Field);

/// <summary>What an expression can name that gives a value.</summary>
/// <param name="Fields">Those of the record or of the row that it is about.</param>
/// <param name="Record">The entity of the record that the workflow runs on.</param>
/// <param name="FieldsOf">Gives the fields of an entity, or null when nothing is known of it.</param>
public sealed record Names(IReadOnlyList<Field> Fields, string Record, Func<string, IReadOnlyList<Field>?> FieldsOf);

/// <summary>All that the value of an expression can depend on.</summary>
/// <param name="Values">What the record or the row has in each field: a text, a long, a date, the id of a record or of a person, or null for nothing.</param>
/// <param name="Person">Who runs the workflow.</param>
public sealed record Situation(IReadOnlyDictionary<string, object?> Values, Guid Person)
{
    private static readonly Dictionary<Through, object?> _none = [];

    /// <summary>The record that the workflow runs on.</summary>
    public Guid Record { get; init; }

    /// <summary>The day that it is where the application is used.</summary>
    public DateOnly Today { get; init; }

    /// <summary>What other records have in the fields that the expression names.</summary>
    public IReadOnlyDictionary<Through, object?> Others { get; init; } = _none;
}

/// <summary>Something in an expression is wrong.</summary>
/// <param name="at">Where in the text, from 0.</param>
public sealed class ExpressionException(int at, string message, ProblemCode code = ProblemCode.Value) : Exception(message)
{
    public int At => at;

    public ProblemCode Code => code;
}
