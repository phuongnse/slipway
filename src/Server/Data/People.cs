using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The people that Slipway knows, the sessions in which they are signed in, and which roles they have in one application.
/// Somebody becomes known by signing in.
/// Who they are is told by whoever vouches for them; what they may do is kept here and nowhere else.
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
    ];

    private readonly Application _application;
    private readonly NpgsqlDataSource _source;

    internal People(Application application, NpgsqlDataSource source)
    {
        _application = application;
        _source = source;
    }

    /// <summary>Knows somebody again who has signed in, or from now on.</summary>
    /// <param name="issuer">Who vouches for them.</param>
    /// <param name="subject">What the issuer calls them, for good.</param>
    /// <param name="name">What people call them. It can change, and two may have the same.</param>
    /// <returns>Their id in Slipway.</returns>
    public async Task<Guid> MeetAsync(string issuer, string subject, string name, CancellationToken cancel = default)
    {
        await using var command = _source.CreateCommand(
            """
            INSERT INTO slipway.person (id, issuer, subject, name) VALUES ($1, $2, $3, $4)
            ON CONFLICT (issuer, subject) DO UPDATE SET name = excluded.name RETURNING id
            """);
        Add(command, Guid.CreateVersion7(), issuer, subject, name);
        return (Guid)(await command.ExecuteScalarAsync(cancel))!;
    }

    /// <summary>Begins a session, and forgets all whose time is over.</summary>
    /// <returns>Its id, which only the browser of the person may learn.</returns>
    public async Task<Guid> StartSessionAsync(Guid person, TimeSpan length, CancellationToken cancel = default)
    {
        var id = Guid.NewGuid();
        await using var forget = _source.CreateCommand("DELETE FROM slipway.session WHERE until < now()");
        await forget.ExecuteNonQueryAsync(cancel);
        await using var command = _source.CreateCommand("INSERT INTO slipway.session (id, person, until) VALUES ($1, $2, now() + $3)");
        Add(command, id, person, length);
        await command.ExecuteNonQueryAsync(cancel);
        return id;
    }

    /// <summary>Ends a session. Like <see cref="FindAsync(Guid)"/>, which comes before it, nothing can cancel that.</summary>
    public async Task EndSessionAsync(Guid session)
    {
        await using var command = _source.CreateCommand("DELETE FROM slipway.session WHERE id = $1");
        Add(command, session);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>
    /// Asks whose session it is. Every request begins with that, also the one that signs out. If it could be cancelled,
    /// whoever signs out and closes the browser at once would stay signed in.
    /// </summary>
    /// <returns>The person with the roles that they have now, or null when there is no such session.</returns>
    public async Task<Person?> FindAsync(Guid session) =>
        (await ReadAsync("WHERE id = (SELECT person FROM slipway.session WHERE id = $2 AND until > now())", [session], CancellationToken.None)).SingleOrDefault();

    /// <returns>Everybody who is called this. A name can also be an id, which tells people with the same name apart.</returns>
    public Task<IReadOnlyList<Person>> FindAsync(string name, CancellationToken cancel = default) =>
        ReadAsync("WHERE name = $2 OR id::text = $2", [name], cancel);

    public Task<IReadOnlyList<Person>> ListAsync(CancellationToken cancel = default) => ReadAsync("", [], cancel);

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> GiveAsync(Guid person, string role, CancellationToken cancel = default) =>
        ChangeAsync("INSERT INTO slipway.person_role (person, application, role) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", person, role, cancel);

    /// <returns>Whether that changed anything.</returns>
    public Task<bool> TakeAsync(Guid person, string role, CancellationToken cancel = default) =>
        ChangeAsync("DELETE FROM slipway.person_role WHERE person = $1 AND application = $2 AND role = $3", person, role, cancel);

    private async Task<bool> ChangeAsync(string sql, Guid person, string role, CancellationToken cancel)
    {
        await using var command = _source.CreateCommand(sql);
        Add(command, person, _application.Name, role);
        return await command.ExecuteNonQueryAsync(cancel) > 0;
    }

    private async Task<IReadOnlyList<Person>> ReadAsync(string where, object[] values, CancellationToken cancel)
    {
        await using var command = _source.CreateCommand(
            $"""
            SELECT id, name, array_remove(array_agg(role ORDER BY role), NULL)
            FROM slipway.person LEFT JOIN slipway.person_role ON person = id AND application = $1
            {where} GROUP BY id ORDER BY name, id
            """);
        Add(command, [_application.Name, .. values]);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var people = new List<Person>();
        while (await reader.ReadAsync(cancel))
        {
            people.Add(new Person(reader.GetGuid(0), reader.GetString(1), await reader.GetFieldValueAsync<string[]>(2, cancel)));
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
/// <param name="Roles">Their roles in the application, as they were when this was read.</param>
public sealed record Person(Guid Id, string Name, IReadOnlyList<string> Roles);
