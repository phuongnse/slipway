using Npgsql;

namespace Slipway.Server.Data;

/// <summary>
/// Who may do what with one application in Studio. It has to do with no release, so it holds also while none can be used. It
/// is no role either: the application makes those up, and whoever changes it could give themselves anything.
/// </summary>
public sealed class StudioRights
{
    /// <summary>What a session in Studio has in place of an application. None can be called so.</summary>
    public const string Studio = "";

    internal const string Table =
        """
        CREATE TABLE IF NOT EXISTS slipway.studio_right (
            person uuid REFERENCES slipway.person, application text, name text, PRIMARY KEY (person, application, name))
        """;

    private readonly string _application;
    private readonly NpgsqlDataSource _source;

    internal StudioRights(string application, NpgsqlDataSource source)
    {
        _application = application;
        _source = source;
    }

    /// <summary>Asks whose session it is.</summary>
    /// <returns>The person with the rights that they have now, or null when there is no such session in Studio.</returns>
    public async Task<Builder?> FindAsync(Guid session, CancellationToken cancel = default)
    {
        await using var command = Command(
            $"SELECT id, name, {Of("$1")} FROM {Accounts.Table} WHERE id = (SELECT person FROM slipway.session WHERE id = $2 AND application = '{Studio}' AND until > now())", session);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel)
            ? new Builder(reader.GetGuid(0), reader.GetString(1), Read(await reader.GetFieldValueAsync<string[]>(2, cancel)))
            : null;
    }

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> AllowAsync(Guid person, StudioRight right, CancellationToken cancel = default) =>
        ChangeAsync("INSERT INTO slipway.studio_right (application, person, name) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", person, right, cancel);

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> DisallowAsync(Guid person, StudioRight right, CancellationToken cancel = default) =>
        ChangeAsync("DELETE FROM slipway.studio_right WHERE application = $1 AND person = $2 AND name = $3", person, right, cancel);

    /// <summary>What a right is called in the database and in a command.</summary>
    public static string NameOf(StudioRight right) => right switch
    {
        StudioRight.Change => "change",
        StudioRight.Release => "release",
        _ => throw new ArgumentOutOfRangeException(nameof(right)),
    };

    /// <summary>Selects the rights of each person of <see cref="Accounts.Table"/>.</summary>
    /// <param name="application">The parameter with the name of the application.</param>
    internal static string Of(string application) => $"ARRAY(SELECT allowed.name FROM slipway.studio_right allowed WHERE allowed.person = id AND allowed.application = {application})";

    internal static IReadOnlyList<StudioRight> Read(string[] names) => [.. Enum.GetValues<StudioRight>().Where(right => names.Contains(NameOf(right)))];

    private async Task<bool> ChangeAsync(string sql, Guid person, StudioRight right, CancellationToken cancel)
    {
        await using var command = Command(sql, person, NameOf(right));
        return await command.ExecuteNonQueryAsync(cancel) > 0;
    }

    /// <summary>The first parameter is the application.</summary>
    private NpgsqlCommand Command(string sql, params object[] values)
    {
        var command = _source.CreateCommand(sql);
        foreach (var value in values.Prepend(_application))
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }
}

/// <summary>What somebody may do with an application in Studio. Whoever has one of them may see its releases.</summary>
public enum StudioRight
{
    Change,

    /// <summary>Make a release that everybody uses from then on.</summary>
    Release,
}

/// <summary>Somebody who has signed in to Studio.</summary>
/// <param name="Rights">Those that they had when this was read.</param>
public sealed record Builder(Guid Id, string Name, IReadOnlyList<StudioRight> Rights);
