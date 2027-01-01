namespace Slipway.Model.Expressions;

internal enum ValueKind
{
    YesOrNo,
    Text,
    Whole,
    Date,
    Choice,
    Reference,
    Person,

    /// <summary>No value at all.</summary>
    Nothing,
}

/// <summary>What is known of the value of a part of an expression before there is a record.</summary>
internal sealed record ValueType(ValueKind Kind)
{
    /// <summary>The largest whole number that Slipway keeps. The smallest is as far below zero.</summary>
    public const long Most = JsonPlace.MostWhole;

    /// <summary>The field whose value it is, or null when it comes from no field.</summary>
    public string? Field { get; init; }

    /// <summary>The text that stands in the expression, or null when it is none.</summary>
    public string? Literal { get; init; }

    public bool CanBeEmpty { get; init; }

    /// <summary>How many characters a text has at most, or null when that is not limited.</summary>
    public int? MaxLength { get; init; }

    public bool Multiline { get; init; }

    public long Least { get; init; } = -Most;

    public long Largest { get; init; } = Most;

    /// <summary>How many days were counted at most, on or back, from a date that the expression names.</summary>
    public long Counted { get; init; }

    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>The entity of the record that a reference is to.</summary>
    public string? To { get; init; }

    /// <summary>What people read it as in a message.</summary>
    public string Said => Kind switch
    {
        ValueKind.YesOrNo => "a condition",
        ValueKind.Text => "a text",
        ValueKind.Whole => "a whole number",
        ValueKind.Date => "a date",
        ValueKind.Choice => $"one of {string.Join(", ", Choices)}",
        ValueKind.Reference => $"a record of \"{To}\"",
        ValueKind.Person => "a person",
        ValueKind.Nothing => "nothing",
        _ => throw new InvalidOperationException($"Nothing says what {Kind} is."),
    };

    public static ValueType Of(Field field) => new(field.Type switch
    {
        FieldType.Text or FieldType.AutoNumber => ValueKind.Text,
        FieldType.Integer => ValueKind.Whole,
        FieldType.Date => ValueKind.Date,
        FieldType.Choice => ValueKind.Choice,
        FieldType.Reference => ValueKind.Reference,
        FieldType.Person => ValueKind.Person,
        _ => throw new InvalidOperationException($"No expression can name a field of type {field.Type}."),
    })
    {
        Field = field.Name,
        CanBeEmpty = !field.Required,
        MaxLength = field.MaxLength,
        Multiline = field.Multiline,
        Least = field.Min ?? -Most,
        Largest = field.Max ?? Most,
        Choices = [.. field.Choices.Select(choice => choice.Name)],
        To = field.To,
    };

    /// <summary>Whether two values can ever be the same.</summary>
    public static bool CanBeSame(ValueType left, ValueType right) => (left.Kind, right.Kind) switch
    {
        (ValueKind.Nothing, _) => right.CanBeEmpty,
        (_, ValueKind.Nothing) => left.CanBeEmpty,
        (ValueKind.Choice, ValueKind.Text) => right.Literal is not null,
        (ValueKind.Text, ValueKind.Choice) => left.Literal is not null,
        (ValueKind.Choice, ValueKind.Choice) => left.Choices.Intersect(right.Choices).Any(),
        _ => left.Kind == right.Kind && left.To == right.To,
    };
}
