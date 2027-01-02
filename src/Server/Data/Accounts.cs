using Npgsql;

namespace Slipway.Server.Data;

/// <summary>
/// The people that Slipway knows, and the sessions in which they are signed in. Somebody becomes known by signing in, and
/// whoever vouches for them says who they are. No release says anything about that. What a session is worth in an
/// application <see cref="People"/> says, and in Studio <see cref="StudioRights"/>.
/// </summary>
public sealed class Accounts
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
        "CREATE TABLE IF NOT EXISTS slipway.session (id uuid PRIMARY KEY, person uuid NOT NULL REFERENCES slipway.person, until timestamptz NOT NULL)",
        // A session that is older has neither, so it is nobody's any more, and goes when its time is over.
        "ALTER TABLE slipway.session ADD COLUMN IF NOT EXISTS application text, ADD COLUMN IF NOT EXISTS sign_in text, ADD COLUMN IF NOT EXISTS code text",
    ];

    private readonly NpgsqlDataSource _source;

    internal Accounts(NpgsqlDataSource source) => _source = source;

    /// <summary>Knows somebody again who has signed in, or from now on.</summary>
    /// <param name="issuer">Who vouches for them.</param>
    /// <param name="subject">What the issuer calls them, for good.</param>
    /// <param name="name">What people call them. It can change, and two may have the same.</param>
    /// <returns>Their id in Slipway.</returns>
    public async Task<Guid> MeetAsync(string issuer, string subject, string name, CancellationToken cancel = default)
    {
        await using var command = Command(
            """
            INSERT INTO slipway.person (id, issuer, subject, name) VALUES ($1, $2, $3, $4)
            ON CONFLICT (issuer, subject) DO UPDATE SET name = excluded.name RETURNING id
            """, Guid.CreateVersion7(), issuer, subject, name);
        return (Guid)(await command.ExecuteScalarAsync(cancel))!;
    }

    /// <summary>Begins a session, and forgets all whose time is over.</summary>
    /// <param name="application">Into which they have come, or <see cref="StudioRights.Studio"/>.</param>
    /// <param name="signIn">The sign-in through which they have come. The session is worth something only there.</param>
    /// <param name="code">What the sign-in says of the record to which they belong, or null when it says nothing of that.</param>
    /// <returns>Its id, which only the browser of the person may learn.</returns>
    public async Task<Guid> StartSessionAsync(Guid person, string application, string signIn, string? code, TimeSpan length, CancellationToken cancel = default)
    {
        var id = Guid.NewGuid();
        await using var forget = Command("DELETE FROM slipway.session WHERE until < now()");
        await forget.ExecuteNonQueryAsync(cancel);
        await using var command = Command("INSERT INTO slipway.session (id, person, until, application, sign_in, code) VALUES ($1, $2, now() + $3, $4, $5, $6)",
            id, person, length, application, signIn, (object?)code ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancel);
        return id;
    }

    /// <summary>
    /// Ends a session. Nothing can cancel that, nor <see cref="Database.NewestOfAsync"/>, which the request asks before it.
    /// Otherwise whoever signs out and closes the browser at once would stay signed in.
    /// </summary>
    public async Task EndSessionAsync(Guid session)
    {
        await using var command = Command("DELETE FROM slipway.session WHERE id = $1", session);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <returns>Everybody who is called this, with what they were given in an application. A name can also be an id, which tells people with the same name apart.</returns>
    public Task<IReadOnlyList<KnownPerson>> FindAsync(string application, string name, CancellationToken cancel = default) => ReadAsync("WHERE name = $2 OR id::text = $2", [application, name], cancel);

    /// <returns>Everybody, with what they were given in an application.</returns>
    public Task<IReadOnlyList<KnownPerson>> ListAsync(string application, CancellationToken cancel = default) => ReadAsync("", [application], cancel);

    private async Task<IReadOnlyList<KnownPerson>> ReadAsync(string where, object[] values, CancellationToken cancel)
    {
        await using var command = Command(
            $"""
            SELECT id, name, issuer, ARRAY(SELECT role FROM slipway.person_role WHERE person = id AND application = $1 ORDER BY role), {StudioRights.Of("$1")}
            FROM {Table} {where} ORDER BY name, id
            """, values);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var people = new List<KnownPerson>();
        while (await reader.ReadAsync(cancel))
        {
            people.Add(new KnownPerson(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), await reader.GetFieldValueAsync<string[]>(3, cancel), StudioRights.Read(await reader.GetFieldValueAsync<string[]>(4, cancel))));
        }

        return people;
    }

    private NpgsqlCommand Command(string sql, params object[] values)
    {
        var command = _source.CreateCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }
}

/// <param name="Issuer">Who vouches for them. Two people from different places can have the same name.</param>
/// <param name="Roles">Those that were given to them in the application. It may no longer have one.</param>
/// <param name="Rights">What they may do with the application in Studio.</param>
public sealed record KnownPerson(Guid Id, string Name, string Issuer, IReadOnlyList<string> Roles, IReadOnlyList<StudioRight> Rights);
