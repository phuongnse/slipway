using System.Globalization;
using Slipway.Model.Expressions;

namespace Slipway.Server.Data;

/// <summary>
/// Writes a condition so that PostgreSQL answers it for many records at once. The answer is the one that
/// <see cref="Expression.IsTrue"/> gives for each: nothing is the same as nothing, and something else than every value.
/// </summary>
internal static class SqlCondition
{
    /// <param name="table">What the query calls the table of the records. An index needs no name for it.</param>
    /// <param name="belongsTo">Writes whether the person belongs to what a field refers to, or with null to the record itself. Only a right asks that.</param>
    /// <returns>The condition, in which $1 is who is asking. All else stands in it as it is, or no index with the same condition would be used.</returns>
    public static string Of(Expression condition, string? table = null, Func<string?, string>? belongsTo = null)
    {
        return Of(condition.Root);

        string Of(Node node) => node switch
        {
            // It has no characters that cannot be seen. PostgreSQL takes a \ as it stands.
            TextNode text => $"'{text.Value.Replace("'", "''", StringComparison.Ordinal)}'",

            // PostgreSQL would count with a small one in fewer bytes than the columns have.
            WholeNode whole => $"({whole.Value.ToString(CultureInfo.InvariantCulture)})::bigint",
            NothingNode => "NULL",
            FieldNode field => Column(Sql.Column(field.Name)),
            CallNode { Name: Expression.CurrentUser } => "$1",
            CallNode { Name: Expression.CurrentRecord } => Column(Sql.Id),
            CallNode { Name: Expression.BelongsTo } belongs when belongsTo is not null => belongsTo(Expression.BelongingOf(belongs)),
            NotNode not => $"(NOT {Of(not.Operand)})",

            // There is always somebody who asks. An index finds what = compares, and not what IS NOT DISTINCT FROM does.
            PairNode { Joining: Joining.Same, Left: FieldNode field, Right: CallNode { Name: Expression.CurrentUser } } => IsPerson(field),
            PairNode { Joining: Joining.Same, Left: CallNode { Name: Expression.CurrentUser }, Right: FieldNode field } => IsPerson(field),
            PairNode pair => $"({Of(pair.Left)} {SignOf(pair.Joining)} {Of(pair.Right)})",
            _ => throw new InvalidOperationException($"No condition has {node}."),
        };

        string Column(string name) => table is null ? name : $"{table}.{name}";

        string IsPerson(FieldNode field) => $"({Of(field)} = $1 AND {Of(field)} IS NOT NULL)";
    }

    private static string SignOf(Joining of) => of switch
    {
        Joining.And => "AND",
        Joining.Or => "OR",
        Joining.Same => "IS NOT DISTINCT FROM",
        Joining.Other => "IS DISTINCT FROM",
        Joining.Plus => "+",
        Joining.Minus => "-",
        _ => throw new InvalidOperationException($"Nothing says how PostgreSQL writes {of}."),
    };
}
