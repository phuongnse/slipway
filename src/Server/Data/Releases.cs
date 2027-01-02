using System.Runtime.CompilerServices;
using System.Text.Json;
using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The releases of one application. Each has all files of it, in the form that <see cref="ApplicationFolder"/> reads, and
/// stays as it is for good. The newest is the one that runs. <see cref="Database.ReleaseAsync"/> adds one, together with
/// the tables that it needs.
/// </summary>
public sealed class Releases
{
    /// <summary>How many are on one page of the list.</summary>
    public const int PageSize = 20;

    /// <summary>What makes the table, after those of <see cref="Accounts"/>. "files" is an object with the text of each file by its path.</summary>
    internal static readonly IReadOnlyList<string> Tables =
    [
        """
        CREATE TABLE IF NOT EXISTS slipway.release (
            application text, number integer, at timestamptz NOT NULL DEFAULT now(), files jsonb NOT NULL, PRIMARY KEY (application, number))
        """,
        // Who made it in Studio, or nothing when a command did.
        "ALTER TABLE slipway.release ADD COLUMN IF NOT EXISTS person uuid REFERENCES slipway.person",
    ];

    /// <summary>Asks which is the newest release of an application, with one look into the key of the table. <see cref="MarkAsync"/> reads the answer.</summary>
    internal const string NewestMark = "SELECT number, at FROM slipway.release WHERE application = $1 ORDER BY number DESC LIMIT 1";

    // What Read reads.
    private const string Columns = $"number, at, files::text, (SELECT name FROM {Accounts.Table} WHERE id = release.person)";

    private readonly string _application;
    private readonly NpgsqlDataSource _source;

    internal Releases(string application, NpgsqlDataSource source)
    {
        _application = application;
        _source = source;
    }

    /// <returns>All of them, the oldest first. They are read one by one, since over the years there can be many.</returns>
    public async IAsyncEnumerable<Release> ListAsync([EnumeratorCancellation] CancellationToken cancel = default)
    {
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var command = Select(connection, _application, "ORDER BY number");
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            yield return Read(reader);
        }
    }

    /// <param name="page">Which page, from 0.</param>
    /// <returns>A page of them, the newest first, each with the one before it, and how many there are on all pages.</returns>
    public async Task<(IReadOnlyList<(Release Release, Release? Before)> Releases, long Total)> PageAsync(int page, CancellationToken cancel = default)
    {
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM slipway.release WHERE application = $1", connection) { Parameters = { new() { Value = _application } } };
        var total = (long)(await count.ExecuteScalarAsync(cancel))!;
        // One more, since the last of the page has one before it too.
        await using var command = Select(connection, _application, $"ORDER BY number DESC LIMIT {PageSize + 1} OFFSET $2");
        command.Parameters.Add(new() { Value = (long)page * PageSize });
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var found = new List<Release>();
        while (await reader.ReadAsync(cancel))
        {
            found.Add(Read(reader));
        }

        return ([.. found.Take(PageSize).Select((release, index) => (release, found.ElementAtOrDefault(index + 1)))], total);
    }

    public async Task<Release?> NewestAsync(CancellationToken cancel = default)
    {
        await using var connection = await _source.OpenConnectionAsync(cancel);
        return await NewestAsync(connection, _application, cancel);
    }

    /// <returns>The release with this number, or null when there is none.</returns>
    public async Task<Release?> FindAsync(int number, CancellationToken cancel = default)
    {
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var command = Select(connection, _application, "AND number = $2");
        command.Parameters.Add(new() { Value = number });
        return await OneAsync(command, cancel);
    }

    internal static async Task<ReleaseMark> MarkAsync(NpgsqlDataReader newest, CancellationToken cancel) =>
        await newest.ReadAsync(cancel) ? new ReleaseMark(newest.GetInt32(0), newest.GetFieldValue<DateTimeOffset>(1)) : default;

    internal static async Task<Release?> NewestAsync(NpgsqlConnection connection, string application, CancellationToken cancel)
    {
        await using var command = Select(connection, application, "ORDER BY number DESC LIMIT 1");
        return await OneAsync(command, cancel);
    }

    internal static async Task<Release> AddAsync(NpgsqlConnection connection, string application, int number, IReadOnlyDictionary<string, string> files, Guid? by, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(
            $"""
            WITH added AS (INSERT INTO slipway.release (application, number, files, person) VALUES ($1, $2, $3::jsonb, $4) RETURNING *)
            SELECT {Columns} FROM added release
            """, connection)
        {
            Parameters = { new() { Value = application }, new() { Value = number }, new() { Value = JsonSerializer.Serialize(files) }, new() { Value = (object?)by ?? DBNull.Value } },
        };
        return (await OneAsync(command, cancel))!;
    }

    private static NpgsqlCommand Select(NpgsqlConnection connection, string application, string which) =>
        new($"SELECT {Columns} FROM slipway.release WHERE application = $1 {which}", connection) { Parameters = { new() { Value = application } } };

    private static async Task<Release?> OneAsync(NpgsqlCommand command, CancellationToken cancel)
    {
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? Read(reader) : null;
    }

    private static Release Read(NpgsqlDataReader reader) =>
        new(reader.GetInt32(0), reader.GetFieldValue<DateTimeOffset>(1), JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(2))!, reader.IsDBNull(3) ? null : reader.GetString(3));
}

/// <param name="Number">They count up from 1 in each application.</param>
/// <param name="Files">The text of each file, by its path.</param>
/// <param name="By">What whoever made it in Studio is called now, or null when a command did.</param>
public sealed record Release(int Number, DateTimeOffset At, IReadOnlyDictionary<string, string> Files, string? By)
{
    public ReleaseMark Mark => new(Number, At);

    /// <summary>What to say when an application has no release.</summary>
    public static string NothingOf(string application) =>
        $"Nothing is released under the name \"{application}\". The setting application is the name that stands in application.json. Take the folder of the application in with the command release, such as release samples/trade-permits.";

    /// <exception cref="RefusedApplicationException">There is none, or this Slipway does not understand it. An older one may have taken it in.</exception>
    public static Application Read(string application, Release? release)
    {
        if (release is null)
        {
            throw new RefusedApplicationException([new Problem(ProblemCode.Missing, "", "", NothingOf(application))]);
        }

        var (read, problems) = ApplicationFolder.Read(release.Files);
        return read ?? throw new RefusedApplicationException([new Problem(ProblemCode.Value, "", "",
            $"This Slipway does not understand release {release.Number}. Get its files with the command export {release.Number} <folder>, correct them, and release that folder."), .. problems]);
    }
}

/// <summary>
/// What tells one release from every other. The number alone would not: after the database was brought back from before,
/// the next release gets a number that another one has had. The default stands for none.
/// </summary>
public readonly record struct ReleaseMark(int Number, DateTimeOffset At);

/// <summary>The paths of the files that are not the same in two releases.</summary>
public sealed record FileChanges(IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    public bool None => Added.Count + Changed.Count + Removed.Count == 0;

    public static FileChanges Between(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) => new(
        InOrder(after.Keys.Except(before.Keys)),
        InOrder(after.Keys.Where(file => before.TryGetValue(file, out var text) && text != after[file])),
        InOrder(before.Keys.Except(after.Keys)));

    private static List<string> InOrder(IEnumerable<string> files) => [.. files.Order(StringComparer.Ordinal)];
}
