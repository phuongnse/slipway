using System.Globalization;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// What somebody entered for the fields of a record. Here it is read, and here people are told what is wrong with it
/// before it is written. The database holds the rules of the fields too, as <see cref="Rule"/> states them: a rule that
/// is added or changed here is added or changed there.
/// </summary>
internal static class Entry
{
    /// <summary>How a date is written wherever a program reads it.</summary>
    public const string DateForm = "yyyy-MM-dd";

    /// <param name="fields">The fields that are to be written. One that nothing was entered for is empty.</param>
    /// <param name="entered">What was entered for each field, by its name.</param>
    /// <returns>What the database is to keep for each field, and everything that is wrong.</returns>
    public static (Dictionary<string, object?> Values, List<FieldProblem> Problems) Read(IEnumerable<Field> fields, IReadOnlyDictionary<string, string?> entered)
    {
        var values = new Dictionary<string, object?>();
        var problems = new List<FieldProblem>();
        foreach (var field in fields)
        {
            var (value, problem) = Read(field, entered.GetValueOrDefault(field.Name));
            values[field.Name] = value;
            if (problem is { } code)
            {
                problems.Add(new FieldProblem(field.Name, code));
            }
        }

        problems.AddRange(entered.Keys.Where(name => !values.ContainsKey(name)).Select(name => new FieldProblem(name, FieldProblemCode.Unknown)));
        return (values, problems);
    }

    /// <summary>The same for the rows of one kind, all of which were entered.</summary>
    public static (List<Dictionary<string, object?>> Rows, List<FieldProblem> Problems) Read(RowKind kind, IReadOnlyList<EnteredRow> entered)
    {
        if (entered.Count > Records.MostRows)
        {
            return ([], [new FieldProblem(kind.Name, FieldProblemCode.TooMany)]);
        }

        var rows = new List<Dictionary<string, object?>>();
        var problems = new List<FieldProblem>();
        if (kind.Required && entered.Count == 0)
        {
            problems.Add(new FieldProblem(kind.Name, FieldProblemCode.Missing));
        }

        var there = new HashSet<(string Field, object Value)>();
        foreach (var (index, row) in entered.Index())
        {
            var place = new RowPlace(kind.Name, index);
            var (values, wrong) = Read(kind.Fields, row.Values);
            rows.Add(values);
            problems.AddRange(wrong.Select(problem => problem with { Row = place }));
            problems.AddRange(kind.Fields.Where(field => field.Unique && values[field.Name] is { } value && !there.Add((field.Name, value)))
                .Select(field => new FieldProblem(field.Name, FieldProblemCode.Repeated, place)));
        }

        return (rows, problems);
    }

    /// <summary>The same as <see cref="TextOf(object?)"/> for each field.</summary>
    public static Dictionary<string, string?> TextsOf(IReadOnlyDictionary<string, object?> values) => values.ToDictionary(value => value.Key, value => TextOf(value.Value));

    /// <summary>What the database keeps, as the text that it is everywhere else. There is one for each value, so two can be compared.</summary>
    public static string? TextOf(object? value) => value switch
    {
        null or DBNull => null,
        string text => text,
        long number => number.ToString(CultureInfo.InvariantCulture),
        Guid id => id.ToString(),
        DateOnly day => day.ToString(DateForm, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"No field keeps a {value.GetType()}."),
    };

    private static (object? Value, FieldProblemCode? Problem) Read(Field field, string? entered)
    {
        var text = Kept(entered ?? "");
        return text switch
        {
            null => (null, FieldProblemCode.NotText),
            "" => (null, field.Required ? FieldProblemCode.Missing : null),
            _ => field.Type switch
            {
                FieldType.Text when !field.Multiline && text.Contains('\n', StringComparison.Ordinal) => (null, FieldProblemCode.TooManyLines),
                FieldType.Text => text.EnumerateRunes().Count() > field.MaxLength ? (null, FieldProblemCode.TooLong) : (text, null),
                FieldType.Integer => Whole(field, text),
                FieldType.Choice => field.Choices.Any(choice => choice.Name == text) ? (text, null) : (null, FieldProblemCode.NotAChoice),
                FieldType.Reference => Guid.TryParseExact(text, "D", out var id) ? (id, null) : (null, FieldProblemCode.NotARecord),
                _ => throw new InvalidOperationException($"Nobody can enter a field of type {field.Type}."),
            },
        };
    }

    /// <returns>What somebody typed as the database keeps it, or null when it cannot.</returns>
    public static string? Kept(string typed)
    {
        try
        {
            // The same letter can be written in two ways, such as ế as one character or as three. Only one is kept.
            // And a line ends in one way, whatever the browser and its computer have.
            var text = typed.Normalize().Trim().ReplaceLineEndings("\n");
            return text.Contains('\0', StringComparison.Ordinal) ? null : text; // PostgreSQL cannot hold it.
        }
        catch (ArgumentException)
        {
            return null; // It has half a character.
        }
    }

    private static (object? Value, FieldProblemCode? Problem) Whole(Field field, string text)
    {
        // Nothing between the digits: 1.234 is a thousand in one language and one and a bit in another.
        var digits = text.AsSpan(text[0] is '-' or '+' ? 1 : 0);
        if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
        {
            return (null, FieldProblemCode.NotInteger);
        }

        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= field.Min && number <= field.Max
            ? (number, null)
            : (null, FieldProblemCode.OutOfRange);
    }
}
