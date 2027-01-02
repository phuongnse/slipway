using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The people that Slipway knows, the sessions in which they are signed in, and which roles they were given in one
/// application. Somebody becomes known by signing in. Who they are is told by whoever vouches for them. The roles that
/// were given are kept here. A sign-in can add one, which is not kept: it counts in its sessions while the record to
/// which somebody belongs is there.
/// </summary>
public sealed class People
{
    /// <summary>The table of the people. It has an id and a name for each, and nobody is ever taken out of it.</summary>
    internal const string Table = "slipway.person";

    /// <summary>What makes the tables. They lie beside those of the applications, whose schemas all begin with "app-".</summary>
    internal static readonly IReadOnlyList<string> Tables =
    [
        "CREATE SCHEMA IF NOT EXISTS slipway",
        """
        CREATE TABLE IF NOT EXISTS slipway.person (
            id uuid PRIMARY KEY, issuer text NOT NULL, subject text NOT NULL, name text NOT NULL, UNIQUE (issuer, subject))
        """,
        """
        CREATE TABLE IF NOT EXISTS slipway.person_role (
            person uuid REFERENCES slipway.person, application text, role text, PRIMARY KEY (person, application, role))
        """,
        "CREATE TABLE IF NOT EXISTS slipway.session (id uuid PRIMARY KEY, person uuid NOT NULL REFERENCES slipway.person, until timestamptz NOT NULL)",
        // A session that is older has neither, so it is nobody's any more, and goes when its time is over.
        "ALTER TABLE slipway.session ADD COLUMN IF NOT EXISTS application text, ADD COLUMN IF NOT EXISTS sign_in text, ADD COLUMN IF NOT EXISTS code text",
    ];

    private readonly Application _application;
    private readonly DataOfRelease _data;
    private readonly Sql _sql;

    internal People(Application application, DataOfRelease data, Sql sql)
    {
        _sql = sql;
        _application = application;
        _data = data;
    }

    /// <summary>Knows somebody again who has signed in, or from now on.</summary>
    /// <param name="issuer">Who vouches for them.</param>
    /// <param name="subject">What the issuer calls them, for good.</param>
    /// <param name="name">What people call them. It can change, and two may have the same.</param>
    /// <returns>Their id in Slipway.</returns>
    public Task<Guid> MeetAsync(string issuer, string subject, string name, CancellationToken cancel = default) => _data.OfNoReleaseAsync(async connection =>
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO slipway.person (id, issuer, subject, name) VALUES ($1, $2, $3, $4)
            ON CONFLICT (issuer, subject) DO UPDATE SET name = excluded.name RETURNING id
            """, connection);
        Add(command, Guid.CreateVersion7(), issuer, subject, name);
        return (Guid)(await command.ExecuteScalarAsync(cancel))!;
    }, cancel);

    /// <summary>Begins a session, and forgets all whose time is over.</summary>
    /// <param name="signIn">The sign-in through which they have come. The session is worth something only there.</param>
    /// <param name="code">What the sign-in says of the record to which they belong, or null when it says nothing of that.</param>
    /// <returns>Its id, which only the browser of the person may learn.</returns>
    public Task<Guid> StartSessionAsync(Guid person, string signIn, string? code, TimeSpan length, CancellationToken cancel = default) => _data.OfNoReleaseAsync(async connection =>
    {
        var id = Guid.NewGuid();
        await using var forget = new NpgsqlCommand("DELETE FROM slipway.session WHERE until < now()", connection);
        await forget.ExecuteNonQueryAsync(cancel);
        await using var command = new NpgsqlCommand("INSERT INTO slipway.session (id, person, until, application, sign_in, code) VALUES ($1, $2, now() + $3, $4, $5, $6)", connection);
        Add(command, id, person, length, _application.Name, signIn, (object?)code ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancel);
        return id;
    }, cancel);

    /// <summary>Ends a session. Like <see cref="FindAsync(Guid, string)"/>, which comes before it, nothing can cancel that.</summary>
    public Task EndSessionAsync(Guid session) => _data.OfNoReleaseAsync(async connection =>
    {
        await using var command = new NpgsqlCommand("DELETE FROM slipway.session WHERE id = $1", connection);
        Add(command, session);
        return await command.ExecuteNonQueryAsync(CancellationToken.None);
    }, CancellationToken.None);

    /// <summary>
    /// Asks whose session it is. Every request begins with that, also the one that signs out. If it could be cancelled,
    /// whoever signs out and closes the browser at once would stay signed in.
    /// </summary>
    /// <returns>The person with the roles that they have now, or null when there is no such session for this sign-in.</returns>
    public Task<Person?> FindAsync(Guid session, string signIn) => _data.ReadAsync(async connection =>
    {
        Person? person = (await ReadAsync(connection, "WHERE id = (SELECT person FROM slipway.session WHERE id = $2 AND application = $1 AND sign_in = $3 AND until > now())", [session, signIn], CancellationToken.None)).SingleOrDefault();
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
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        if (!await reader.ReadAsync(CancellationToken.None))
        {
            // It has ended just now, or is from before the sign-in said that.
            return null;
        }

        var belongs = new Belonging(to.Entity, reader.GetString(0), await reader.IsDBNullAsync(1, CancellationToken.None) ? null : reader.GetGuid(1));
        return person with { Belongs = belongs, Roles = belongs.Record is null || through.Role is null ? person.Roles : [.. person.Roles.Append(through.Role).Distinct()] };
    }, CancellationToken.None);

    /// <returns>Everybody who is called this. A name can also be an id, which tells people with the same name apart.</returns>
    public Task<IReadOnlyList<KnownPerson>> FindAsync(string name, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => ReadAsync(connection, "WHERE name = $2 OR id::text = $2", [name], cancel), cancel);

    public Task<IReadOnlyList<KnownPerson>> ListAsync(CancellationToken cancel = default) =>
        _data.ReadAsync(connection => ReadAsync(connection, "", [], cancel), cancel);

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

    private async Task<IReadOnlyList<KnownPerson>> ReadAsync(NpgsqlConnection connection, string where, object[] values, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT id, name, issuer, array_remove(array_agg(role ORDER BY role), NULL)
            FROM slipway.person LEFT JOIN slipway.person_role ON person = id AND application = $1
            {where} GROUP BY id ORDER BY name, id
            """, connection);
        Add(command, [_application.Name, .. values]);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var people = new List<KnownPerson>();
        while (await reader.ReadAsync(cancel))
        {
            people.Add(new KnownPerson(reader.GetGuid(0), reader.GetString(1), await reader.GetFieldValueAsync<string[]>(3, cancel), reader.GetString(2)));
        }

        return people;
    }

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
public record Person(Guid Id, string Name, IReadOnlyList<string> Roles)
{
    /// <summary>To what they belong by the sign-in through which they have come, or null when that says nothing of it.</summary>
    public Belonging? Belongs { get; init; }
}

/// <param name="Code">What the sign-in says.</param>
/// <param name="Record">The one that has this code, or null when none has it now.</param>
public sealed record Belonging(string Entity, string Code, Guid? Record);

/// <param name="Issuer">Who vouches for them. Two people from different places can have the same name.</param>
public sealed record KnownPerson(Guid Id, string Name, IReadOnlyList<string> Roles, string Issuer) : Person(Id, Name, Roles);
