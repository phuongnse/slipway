namespace Slipway.Model.Expressions;

/// <summary>Says what kind of value each part of an expression has, and refuses what cannot be right whatever the record holds.</summary>
/// <param name="names">What it can name when it gives a value that is written, or null when it is a condition.</param>
/// <param name="rightOn">The entity whose records it is about when it is the condition of a right, or null.</param>
internal sealed class Checker(IReadOnlyList<Field> fields, Names? names = null, string? rightOn = null)
{
    public const string CurrentUser = "currentUser";
    public const string CurrentRecord = "currentRecord";
    public const string Today = "today";
    public const string AddDays = "addDays";
    public const string BelongsTo = "belongsTo";

    /// <summary>How many days an expression can count on or back from a date at most. That is a hundred years.</summary>
    public const int MostDays = 36_500;

    /// <exception cref="ExpressionException">Something in it cannot be right.</exception>
    /// <exception cref="UnknownEntityException">It names a field of an entity of which nothing is known.</exception>
    public ValueType TypeOf(Node node) => node switch
    {
        TextNode text => new ValueType(ValueKind.Text) { Literal = text.Value, MaxLength = text.Value.EnumerateRunes().Count() },
        WholeNode whole => new ValueType(ValueKind.Whole) { Least = whole.Value, Largest = whole.Value },
        NothingNode => new ValueType(ValueKind.Nothing) { CanBeEmpty = true },
        FieldNode name => ValueType.Of(FieldOf(fields, name.Name, name.At)),
        ThroughNode through => TypeOf(through),
        CallNode call => TypeOf(call),
        NotNode not => Condition(not.Operand),
        PairNode { Joining: Joining.And or Joining.Or } pair => Condition(pair.Left, pair.Right),
        PairNode { Joining: Joining.Plus or Joining.Minus } sum => TypeOfSum(sum),
        PairNode pair => TypeOfComparison(pair),
        _ => throw new InvalidOperationException($"Nothing says what {node} is."),
    };

    public void MustBeCondition(Node node)
    {
        var type = TypeOf(node);
        if (type.Kind != ValueKind.YesOrNo)
        {
            throw new ExpressionException(node.At, $"A condition belongs here, such as status == 'submitted', and this is {type.Said}.");
        }
    }

    /// <summary>
    /// Asks whether every value that an expression can have fits a field. One that does not would be found only when
    /// somebody runs the step, who can do nothing about it.
    /// </summary>
    public void MustFit(Node node, Field field)
    {
        var (type, wanted) = (TypeOf(node), ValueType.Of(field));
        MustBeChoice(wanted, type, node);
        if (type.Kind != ValueKind.Nothing && (type.Kind != wanted.Kind && !(wanted.Kind == ValueKind.Choice && type.Literal is not null) || type.To != wanted.To))
        {
            throw Refused($"\"{field.Name}\" is {wanted.Said}, and this is {type.Said}.");
        }

        if (field.Required && type.CanBeEmpty)
        {
            throw Refused($"\"{field.Name}\" has to have a value, and {(type.Field is { } from ? $"\"{from}\" can be empty" : "this is nothing")}.");
        }

        if (type.Literal is { } text && text.Trim() is var trimmed && (trimmed.Length == 0 || trimmed != text))
        {
            throw Refused("A text that is kept is not empty and has no space at its ends.");
        }

        if (wanted.Kind == ValueKind.Text && type.Kind == ValueKind.Text && wanted.MaxLength is { } most && !(type.MaxLength <= most))
        {
            throw Refused($"\"{field.Name}\" has at most {most} characters, and this can be longer.");
        }

        if (type.Multiline && !wanted.Multiline)
        {
            throw Refused($"\"{field.Name}\" has one line, and \"{type.Field}\" can have more.");
        }

        if (type.Kind == ValueKind.Whole && (type.Least < wanted.Least || type.Largest > wanted.Largest))
        {
            throw Refused($"\"{field.Name}\" is a number from {wanted.Least} to {wanted.Largest}, and this can be another one.");
        }

        if (type.Choices.Except(wanted.Choices).Any())
        {
            throw Refused($"\"{field.Name}\" is {wanted.Said}, and this can be {type.Said}.");
        }

        ExpressionException Refused(string message) => new(node.At, message);
    }

    private ValueType TypeOf(ThroughNode node)
    {
        var known = ForValues(node.At, "what another record has");
        var (reference, name) = node.Through;
        var from = ValueType.Of(FieldOf(fields, reference, node.At));
        if (from.To is null)
        {
            throw new ExpressionException(node.At, $"\"{reference}\" is {from.Said}, and only what refers to another record has fields of its own.");
        }

        var there = known.FieldsOf(from.To) ?? throw new UnknownEntityException();
        var type = ValueType.Of(FieldOf(there, name, node.NameAt));
        return type with { Field = $"{reference}.{name}", CanBeEmpty = from.CanBeEmpty || type.CanBeEmpty };
    }

    private ValueType TypeOf(CallNode call)
    {
        switch (call.Name)
        {
            case CurrentUser:
                MustBeGiven(0);
                return new ValueType(ValueKind.Person);
            case CurrentRecord:
                var record = rightOn ?? ForValues(call.At, $"{CurrentRecord}()", rightsToo: true).Record;
                MustBeGiven(0);
                return new ValueType(ValueKind.Reference) { To = record };
            case BelongsTo:
                if (rightOn is null)
                {
                    throw new ExpressionException(call.At, $"Only a right in a role can ask {BelongsTo}().");
                }

                if (call.Given.Count != 1 || TypeOf(call.Given[0]).Kind != ValueKind.Reference)
                {
                    throw new ExpressionException(call.At, $"{BelongsTo} takes a field that refers to another record, such as {BelongsTo}(company), or {CurrentRecord}().");
                }

                return new ValueType(ValueKind.YesOrNo);
            case Today:
                ForValues(call.At, $"{Today}()");
                MustBeGiven(0);
                return new ValueType(ValueKind.Date);
            case AddDays:
                ForValues(call.At, $"{AddDays}()");
                MustBeGiven(2);
                var counted = MustBe(ValueKind.Date, call.Given[0]).Counted;
                var days = MustBe(ValueKind.Whole, call.Given[1]);
                counted += Math.Max(Math.Abs(days.Least), Math.Abs(days.Largest));
                return counted <= MostDays
                    ? new ValueType(ValueKind.Date) { Counted = counted }
                    : throw new ExpressionException(call.Given[1].At, $"At most {MostDays} days can be counted from a date, all together, and this can be more.");
            default:
                throw new ExpressionException(call.At, $"There is no function \"{call.Name}\". Those that there are: {CurrentUser}(), {CurrentRecord}(), {Today}(), {AddDays}(date, days) and {BelongsTo}(field).", ProblemCode.Unknown);
        }

        void MustBeGiven(int count)
        {
            if (call.Given.Count != count)
            {
                throw new ExpressionException(call.At, count == 0 ? $"Nothing stands between the ( ) of {call.Name}." : $"{call.Name} takes a date and how many days to add to it, such as {AddDays}({Today}(), 30).");
            }
        }
    }

    private ValueType TypeOfSum(PairNode sum)
    {
        var (left, right) = (MustBe(ValueKind.Whole, sum.Left), MustBe(ValueKind.Whole, sum.Right));
        var (least, largest) = sum.Joining == Joining.Plus
            ? ((Int128)left.Least + right.Least, (Int128)left.Largest + right.Largest)
            : ((Int128)left.Least - right.Largest, (Int128)left.Largest - right.Least);
        return least >= -ValueType.Most && largest <= ValueType.Most
            ? new ValueType(ValueKind.Whole) { Least = (long)least, Largest = (long)largest }
            : throw new ExpressionException(sum.At, $"This can be a larger number than Slipway keeps, which is {ValueType.Most}.");
    }

    private ValueType TypeOfComparison(PairNode pair)
    {
        var (left, right) = (TypeOf(pair.Left), TypeOf(pair.Right));
        MustBeChoice(left, right, pair.Right);
        MustBeChoice(right, left, pair.Left);
        return ValueType.CanBeSame(left, right)
            ? new ValueType(ValueKind.YesOrNo)
            : throw new ExpressionException(pair.At, $"This compares {left.Said} with {right.Said}, which are never the same.");
    }

    private ValueType Condition(params ReadOnlySpan<Node> parts)
    {
        foreach (var part in parts)
        {
            MustBeCondition(part);
        }

        return new ValueType(ValueKind.YesOrNo);
    }

    /// <summary>Something is to be counted with a value, which nothing can be.</summary>
    private ValueType MustBe(ValueKind kind, Node node)
    {
        var type = TypeOf(node);
        if (type.Kind != kind)
        {
            throw new ExpressionException(node.At, $"{(kind == ValueKind.Date ? "A date" : "A whole number")} belongs here, and this is {type.Said}.");
        }

        return !type.CanBeEmpty ? type : throw new ExpressionException(node.At, $"\"{type.Field}\" can be empty, and nobody can count with nothing.");
    }

    /// <summary>A condition, also that of a right, is asked for every line of a list, and none has needed what only a value has.</summary>
    /// <param name="rightsToo">Whether the condition of a right can name it all the same.</param>
    private Names ForValues(int at, string what, bool rightsToo = false) => names ?? throw new ExpressionException(at,
        $"Only a value that a workflow writes{(rightsToo ? " and a right in a role" : "")} can name {what}. " + (rightOn is null
            ? $"A condition names fields of the record and {CurrentUser}()."
            : $"A right names fields of the record, {CurrentUser}(), {CurrentRecord}() and {BelongsTo}()."));

    private static Field FieldOf(IReadOnlyList<Field> fields, string name, int at) => fields.FirstOrDefault(field => field.Name == name)
        ?? throw new ExpressionException(at, $"There is no field \"{name}\". A text stands between two '.", ProblemCode.Unknown);

    /// <summary>A misspelt choice would only ever be another one.</summary>
    private static void MustBeChoice(ValueType choice, ValueType text, Node where)
    {
        if (choice.Kind == ValueKind.Choice && text.Literal is { } name && !choice.Choices.Contains(name))
        {
            throw new ExpressionException(where.At, $"\"{choice.Field}\" is never '{name}'. It is {choice.Said}.", ProblemCode.Unknown);
        }
    }
}

/// <summary>Nothing can be said about an expression, since the file of an entity that it names is missing or wrong, which is told there.</summary>
internal sealed class UnknownEntityException : Exception;
