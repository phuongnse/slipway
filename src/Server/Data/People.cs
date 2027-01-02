using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// What people are in one application, as a release of it describes that: which roles they have and to what they belong.
/// The roles that were given are kept here. A sign-in can add one, which is not kept: it counts in its sessions while the
/// record to which somebody belongs is there.
/// </summary>
public sealed class People
{
    internal const string Table =
        """
        CREATE TABLE IF NOT EXISTS slipway.person_role (
            person uuid REFERENCES slipway.person, application text, role text, PRIMARY KEY (person, application, role))
        """;

    private readonly Application _application;
    private readonly DataOfRelease _data;
    private readonly Sql _sql;

    internal People(Application application, DataOfRelease data, Sql sql)
    {
        _sql = sql;
        _application = application;
        _data = data;
    }

    /// <summary>Asks whose session it is.</summary>
    /// <returns>The person with the roles that they have now, or null when there is no such session for this sign-in.</returns>
    public Task<Person?> FindAsync(Guid session, string signIn, CancellationToken cancel = default) => _data.ReadAsync(async connection =>
    {
        Person? person = null;
        await using (var ask = new NpgsqlCommand(
            $"""
            SELECT id, name, ARRAY(SELECT role FROM slipway.person_role WHERE person = id AND application = $1 ORDER BY role) FROM {Accounts.Table}
            WHERE id = (SELECT person FROM slipway.session WHERE id = $2 AND application = $1 AND sign_in = $3 AND until > now())
            """, connection))
        {
            Add(ask, _application.Name, session, signIn);
            await using var found = await ask.ExecuteReaderAsync(cancel);
            if (await found.ReadAsync(cancel))
            {
                person = new Person(found.GetGuid(0), found.GetString(1), await found.GetFieldValueAsync<string[]>(2, cancel));
            }
        }

        if (person is null || _application.SignIns.GetValueOrDefault(signIn) is not { BelongsTo: { } to } through)
        {
            return person;
        }

        // Each time anew, so that a record that is added, or gets another code, counts from the next request on.
        await using var command = new NpgsqlCommand(
            $"""
            SELECT session.code, belongs.{Sql.Id} FROM slipway.session LEFT JOIN {_sql.Table(to.Entity)} belongs ON belongs.{Sql.Column(to.Field)} = session.code
            WHERE session.id = $1 AND session.code IS NOT NULL
            """, connection);
        Add(command, session);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        if (!await reader.ReadAsync(cancel))
        {
            // It has ended just now, or is from before the sign-in said that.
            return null;
        }

        var belongs = new Belonging(to.Entity, reader.GetString(0), await reader.IsDBNullAsync(1, cancel) ? null : reader.GetGuid(1));
        return person with { Belongs = belongs, Roles = belongs.Record is null || through.Role is null ? person.Roles : [.. person.Roles.Append(through.Role).Distinct()] };
    }, cancel);

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> GiveAsync(Guid person, string role, CancellationToken cancel = default) =>
        ChangeAsync("INSERT INTO slipway.person_role (person, application, role) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", person, role, cancel);

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> TakeAsync(Guid person, string role, CancellationToken cancel = default) =>
        ChangeAsync("DELETE FROM slipway.person_role WHERE person = $1 AND application = $2 AND role = $3", person, role, cancel);

    private Task<bool> ChangeAsync(string sql, Guid person, string role, CancellationToken cancel) => _data.WriteAsync(async connection =>
    {
        await using var command = new NpgsqlCommand(sql, connection);
        Add(command, person, _application.Name, role);
        return await command.ExecuteNonQueryAsync(cancel) > 0;
    }, cancel);

    private static void Add(NpgsqlCommand command, params object[] values)
    {
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }
    }
}

/// <param name="Id">What Slipway calls them, for good.</param>
/// <param name="Roles">Their roles in the application, as they were when this was read: those that were given to them, and that of the sign-in through which they have come.</param>
public sealed record Person(Guid Id, string Name, IReadOnlyList<string> Roles)
{
    /// <summary>To what they belong by the sign-in through which they have come, or null when that says nothing of it.</summary>
    public Belonging? Belongs { get; init; }
}

/// <param name="Code">What the sign-in says.</param>
/// <param name="Record">The one that has this code, or null when none has it now.</param>
public sealed record Belonging(string Entity, string Code, Guid? Record);
