namespace Slipway.Model.Expressions;

internal enum ValueKind
{
    YesOrNo,
    Text,
    Whole,
    Choice,
    Reference,
    Person,
}

/// <param name="Field">The field whose value it is, or null when the expression itself says the value.</param>
/// <param name="Literal">The text or the number that stands in the expression, or null when it is none.</param>
internal sealed record ValueType(ValueKind Kind, Field? Field = null, object? Literal = null)
{
    public static ValueType Of(Field field) => new(
        field.Type switch
        {
            FieldType.Text or FieldType.AutoNumber => ValueKind.Text,
            FieldType.Integer => ValueKind.Whole,
            FieldType.Choice => ValueKind.Choice,
            FieldType.Reference => ValueKind.Reference,
            FieldType.Person => ValueKind.Person,
            _ => throw new InvalidOperationException($"No expression can name a field of type {field.Type}."),
        },
        field);

    /// <summary>What people read it as in a message.</summary>
    public string Said => Kind switch
    {
        ValueKind.YesOrNo => "a condition",
        ValueKind.Text => "a text",
        ValueKind.Whole => "a whole number",
        ValueKind.Choice => $"one of {string.Join(", ", ChoicesOf(Field!))}",
        ValueKind.Reference => $"a record of \"{Field!.To}\"",
        ValueKind.Person => "a person",
        _ => throw new InvalidOperationException($"Nothing says what {Kind} is."),
    };

    public static IEnumerable<string> ChoicesOf(Field field) => field.Choices.Select(choice => choice.Name);
}

/// <summary>Says what kind of value each part of an expression has, and refuses what cannot be right whatever the record holds.</summary>
internal sealed class Checker(IReadOnlyList<Field> fields)
{
    public const string CurrentUser = "currentUser";

    /// <exception cref="ExpressionException">Something in it cannot be right.</exception>
    public ValueType TypeOf(Node node)
    {
        switch (node)
        {
            case TextNode text:
                return new ValueType(ValueKind.Text, Literal: text.Value);
            case WholeNode whole:
                return new ValueType(ValueKind.Whole, Literal: whole.Value);
            case FieldNode name:
                return ValueType.Of(fields.FirstOrDefault(field => field.Name == name.Name)
                    ?? throw new ExpressionException(name.At, $"There is no field \"{name.Name}\". A text stands between two '.", ProblemCode.Unknown));
            case CallNode call:
                return call.Name == CurrentUser
                    ? new ValueType(ValueKind.Person)
                    : throw new ExpressionException(call.At, $"There is no function \"{call.Name}\". The one that there is is {CurrentUser}().", ProblemCode.Unknown);
            case NotNode not:
                MustBeCondition(not.Operand);
                return new ValueType(ValueKind.YesOrNo);
            case PairNode { Operator: Operator.And or Operator.Or } pair:
                MustBeCondition(pair.Left);
                MustBeCondition(pair.Right);
                return new ValueType(ValueKind.YesOrNo);
            case PairNode pair:
                var (left, right) = (TypeOf(pair.Left), TypeOf(pair.Right));
                MustBeChoice(left, right, pair.Right);
                MustBeChoice(right, left, pair.Left);
                return CanBeSame(left, right)
                    ? new ValueType(ValueKind.YesOrNo)
                    : throw new ExpressionException(pair.At, $"This compares {left.Said} with {right.Said}, which are never the same.");
            default:
                throw new InvalidOperationException($"Nothing says what {node} is.");
        }
    }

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
        if (type.Kind != wanted.Kind && !(wanted.Kind == ValueKind.Choice && type.Literal is string) || type.Field?.To != field.To)
        {
            throw Refused($"\"{field.Name}\" is {wanted.Said}, and this is {type.Said}.");
        }

        if (field.Required && type.Field is { Required: false })
        {
            throw Refused($"\"{field.Name}\" has to have a value, and \"{type.Field.Name}\" can be empty.");
        }

        if (type.Literal is string text && text.Trim() is var trimmed && (trimmed.Length == 0 || trimmed != text))
        {
            throw Refused("A text that is kept is not empty and has no space at its ends.");
        }

        if (type.Kind == ValueKind.Text && field.MaxLength is { } most && (type.Literal is string literal ? literal.EnumerateRunes().Count() : type.Field?.MaxLength ?? int.MaxValue) > most)
        {
            throw Refused($"\"{field.Name}\" has at most {most} characters, and this can be longer.");
        }

        if (type.Field is { Multiline: true } && !field.Multiline)
        {
            throw Refused($"\"{field.Name}\" has one line, and \"{type.Field.Name}\" can have more.");
        }

        if (type.Kind == ValueKind.Whole)
        {
            var (least, largest) = type.Literal is long whole ? (whole, whole) : (type.Field!.Min, type.Field.Max);
            if (least < field.Min || largest > field.Max)
            {
                throw Refused($"\"{field.Name}\" is a number from {field.Min} to {field.Max}, and this can be another one.");
            }
        }

        if (type.Kind == ValueKind.Choice && ValueType.ChoicesOf(type.Field!).Except(ValueType.ChoicesOf(field)).Any())
        {
            throw Refused($"\"{field.Name}\" is {wanted.Said}, and this can be {type.Said}.");
        }

        ExpressionException Refused(string message) => new(node.At, message);
    }

    /// <summary>A misspelt choice would only ever be another one.</summary>
    private static void MustBeChoice(ValueType choice, ValueType text, Node where)
    {
        if (choice.Kind == ValueKind.Choice && text.Literal is string name && !ValueType.ChoicesOf(choice.Field!).Contains(name))
        {
            throw new ExpressionException(where.At, $"\"{choice.Field!.Name}\" is never '{name}'. It is {choice.Said}.", ProblemCode.Unknown);
        }
    }

    private static bool CanBeSame(ValueType left, ValueType right) => (left.Kind, right.Kind) switch
    {
        (ValueKind.Choice, ValueKind.Text) => right.Literal is not null,
        (ValueKind.Text, ValueKind.Choice) => left.Literal is not null,
        (ValueKind.Choice, ValueKind.Choice) => ValueType.ChoicesOf(left.Field!).Intersect(ValueType.ChoicesOf(right.Field!)).Any(),
        (ValueKind.Reference, ValueKind.Reference) => left.Field!.To == right.Field!.To,
        _ => left.Kind == right.Kind,
    };
}
