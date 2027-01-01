using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// What the roles of a person let them do with single records. PostgreSQL alone answers that, for one record as for a
/// whole list, so there is one answer. In every query that asks, $1 is the person.
/// </summary>
internal sealed class Rights(Application application, Sql sql)
{
    private const string Member = "member";

    /// <param name="table">What the query calls the table of the records.</param>
    /// <param name="workflow">The one that is to be run, when it is for that.</param>
    /// <returns>What holds for this person, which is that nothing is allowed when no role says something.</returns>
    public Right Of(Person person, RecordAction action, string entity, string table = Orders.Own, string? workflow = null) => new(
    [
        .. application.GrantsOf(person.Roles, action, entity, workflow)
            .Select(grant => (Condition: grant.Only is { } only ? SqlCondition.Of(only, table, field => BelongsTo(person, entity, field, table)) : null, grant.Fields))
            .GroupBy(grant => grant.Condition)
            .Select(same => new RightPart(same.Key, same.Any(grant => grant.Fields is null) ? null : same.SelectMany(grant => grant.Fields!).ToHashSet())),
    ]);

    /// <summary>
    /// Writes whether the person belongs to a record, by the sign-in through which they have come or by what other records
    /// say. What they belong to is found once, before the records are looked at. So an index finds these also when there
    /// is another way for a record to be let in.
    /// </summary>
    /// <param name="field">The field that refers to it, or null for the record itself.</param>
    private string BelongsTo(Person person, string entity, string? field, string table)
    {
        var to = field is null ? entity : application.Entities[entity].Fields.Single(one => one.Name == field).To!;
        var key = $"{table}.{(field is null ? Sql.Id : Sql.Column(field))}";
        var bySignIn = person.Belongs is { Record: { } record } belongs && belongs.Entity == to ? $"'{record:D}'::uuid" : null;
        if (application.MembersOf(to) is not { } from)
        {
            return bySignIn is null ? "false" : $"({key} IS NOT NULL AND {key} = {bySignIn})";
        }

        var (member, of, only) = application.Entities[from].Members!;
        var (who, what) = ($"{Member}.{Sql.Column(member)}", $"{Member}.{Sql.Column(of)}");
        var counts = only is null ? "" : $" AND {SqlCondition.Of(only, Member)}";

        // None of it is ever neither true nor false, or a "not" before it would go wrong.
        var byRecords = $"ARRAY(SELECT {what} FROM {sql.Table(from)} {Member} WHERE {who} = $1 AND {what} IS NOT NULL{counts})";
        return $"({key} IS NOT NULL AND {key} = ANY ({(bySignIn is null ? byRecords : $"{byRecords} || {bySignIn}")}))";
    }
}

/// <param name="Condition">Which records it lets in, in SQL, or null when it lets in all.</param>
/// <param name="Fields">The fields and kinds of rows that it is about, or null when it is about all.</param>
internal sealed record RightPart(string? Condition, IReadOnlySet<string>? Fields)
{
    public bool IsAbout(string name) => Fields?.Contains(name) != false;
}

/// <summary>What somebody may do with the records of one entity. Each part allows something by itself.</summary>
internal sealed class Right(IReadOnlyList<RightPart> parts)
{
    public bool IsNone => parts.Count == 0;

    /// <summary>Whether it is for every record and all that it has, so that nothing has to be asked.</summary>
    public bool IsWhole => parts.Any(part => part is { Condition: null, Fields: null });

    /// <summary>The condition in SQL for a record to be let in, or null when all are.</summary>
    public string? Condition => IsNone ? "false" : parts.Any(part => part.Condition is null) ? null : $"({string.Join(" OR ", parts.Select(part => part.Condition))})";

    /// <summary>Whether a field or a kind of rows belongs to it for some record.</summary>
    public bool IsEverAbout(string name) => parts.Any(part => part.IsAbout(name));

    /// <summary>Whether a field belongs to it for every record that is let in. Only then can an order or a condition tell nothing that is hidden.</summary>
    public bool IsAlwaysAbout(string name) => parts.All(part => part.IsAbout(name));

    /// <summary>Adds to a query which parts are true for each record.</summary>
    public RightAsked AskIn(Questions questions) => new([.. parts.Select(part => (part, questions.Add(part.Condition)))]);
}

/// <summary>What a query asks about each record beside its fields, each with yes or no.</summary>
internal sealed class Questions
{
    private readonly List<string> _asked = [];

    public IReadOnlyList<string> Columns => _asked;

    /// <param name="condition">In SQL, or null when the answer is always yes.</param>
    /// <returns>Where the answer stands, or null when nothing has to be asked.</returns>
    public int? Add(string? condition)
    {
        if (condition is null)
        {
            return null;
        }

        var there = _asked.IndexOf(condition);
        if (there < 0)
        {
            there = _asked.Count;
            _asked.Add(condition);
        }

        return there;
    }
}

/// <summary>A right that a query has asked about.</summary>
internal sealed class RightAsked(IReadOnlyList<(RightPart Part, int? At)> parts)
{
    /// <param name="first">The column with the first answer of all questions.</param>
    /// <returns>What the person may do with the record that the reader is at.</returns>
    public RightOnRecord Read(NpgsqlDataReader reader, int first) =>
        new([.. parts.Where(part => part.At is not { } at || reader.GetBoolean(first + at)).Select(part => part.Part)]);
}

/// <summary>What somebody may do with one record as it is now.</summary>
internal sealed class RightOnRecord(IReadOnlyList<RightPart> parts)
{
    public bool IsNone => parts.Count == 0;

    /// <summary>Whether nothing of the record is left out.</summary>
    public bool IsWhole => parts.Any(part => part.Fields is null);

    /// <param name="name">That of a field or of a kind of rows.</param>
    public bool IsAbout(string name) => parts.Any(part => part.IsAbout(name));

    /// <returns>Only what belongs to it.</returns>
    public Dictionary<string, T> Only<T>(Dictionary<string, T> values) => IsWhole ? values : values.Where(value => IsAbout(value.Key)).ToDictionary();
}
