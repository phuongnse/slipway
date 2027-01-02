using System.Security.Cryptography;
using System.Text;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// A rule of a field as the database holds it, which lets no record in that breaks it. So a rule that is there is true,
/// and nobody has to look at the records again.
/// </summary>
/// <param name="Name">Says all of the rule. One that changes gets another name, and is another rule.</param>
/// <param name="Constraint">What the database is told.</param>
/// <param name="Broken">Finds the records that stand in the way of a new rule.</param>
/// <param name="Says">What is wrong with them.</param>
/// <param name="Why">The same for a program.</param>
/// <param name="Limit">What the rule allows, where it names that.</param>
internal sealed record Rule(string Name, string Constraint, string Broken, string Says, StuckWhy Why, string? Limit = null)
{
    public static string Unique(string field) => $"{field} unique";

    /// <param name="kept">The one that has the field.</param>
    public static IEnumerable<Rule> Of(Field field, Sql sql, KeptTable kept)
    {
        var table = sql.Table(kept.Name);
        var column = Sql.Column(field.Name);
        if (field.Required)
        {
            yield return Check($"{field.Name} required", $"{column} IS NOT NULL", "without a value", StuckWhy.Empty);
        }

        if (field.MaxLength is { } length)
        {
            yield return Check($"{field.Name} maxLength {length}", $"char_length({column}) <= {length}", $"longer than {length} characters", StuckWhy.TooLong, $"{length}");
        }

        if (field is { Type: FieldType.Text, Multiline: false })
        {
            yield return Check($"{field.Name} one line", $"strpos({column}, chr(10)) = 0", "with more than one line", StuckWhy.TooManyLines);
        }

        if (field.Min is { } min)
        {
            yield return Check($"{field.Name} min {min}", $"{column} >= {min}", $"less than {min}", StuckWhy.TooSmall, $"{min}");
        }

        if (field.Max is { } max)
        {
            yield return Check($"{field.Name} max {max}", $"{column} <= {max}", $"more than {max}", StuckWhy.TooLarge, $"{max}");
        }

        if (field.Choices.Count > 0)
        {
            // Their names are letters and digits, so none can end the quotes.
            var names = field.Choices.Select(choice => $"'{choice.Name}'").Order(StringComparer.Ordinal).ToList();
            yield return Check($"{field.Name} choice {Digest(names)}", $"{column} IN ({string.Join(", ", names)})", $"none of {string.Join(", ", names)}", StuckWhy.NotAChoice);
        }

        // Nothing is not in an empty list either, so a field without a value has to be left out by itself.
        if (field.To is { } to)
        {
            yield return new Rule($"{field.Name} to {Digest([to])}", $"CONSTRAINT \"{field.Name} to {Digest([to])}\" FOREIGN KEY ({column}) REFERENCES {sql.Table(to)}",
                $"{column} IS NOT NULL AND {column} NOT IN (SELECT {Sql.Id} FROM {sql.Table(to)})", $"no \"{to}\" that is there", StuckWhy.NotARecord, to);
        }

        if (field.Type == FieldType.Person)
        {
            yield return new Rule($"{field.Name} person", $"CONSTRAINT \"{field.Name} person\" FOREIGN KEY ({column}) REFERENCES {Accounts.Table}",
                $"{column} IS NOT NULL AND {column} NOT IN (SELECT id FROM {Accounts.Table})", "nobody that Slipway knows", StuckWhy.NotAPerson);
        }

        if (field.Unique)
        {
            // Once within a record for its rows. Two of them can swap their values, so it holds only when all is written.
            var (columns, when) = kept.IsOfRows ? ($"{Sql.Record}, {column}", " DEFERRABLE INITIALLY DEFERRED") : (column, "");

            // The database picks the name, since this rule makes an index, and two tables cannot have one of the same name.
            yield return new Rule(Unique(field.Name), $"UNIQUE ({columns}){when}",
                $"({columns}) IN (SELECT {columns} FROM {table} GROUP BY {columns} HAVING count(*) > 1)", "the same as another", StuckWhy.NotUnique);
        }
    }

    // PostgreSQL cuts a name after 63 bytes, which cannot hold a list or a second name. This differs whenever they do.
    private static string Digest(List<string> names) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(names))))[..12];

    // No value is no wrong value: a check that has nothing to compare is not false.
    private static Rule Check(string name, string isTrue, string says, StuckWhy why, string? limit = null) =>
        new(name, $"CONSTRAINT \"{name}\" CHECK ({isTrue})", $"NOT ({isTrue})", says, why, limit);
}
