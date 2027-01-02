using System.Globalization;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// What the program does instead of serving when it is started with words. They release an application, and give and
/// take roles. Whoever has the settings of an installation may do that, so the first release and the first role come this way.
/// </summary>
internal static class Commands
{
    private const string Usage = """
        Slipway knows these commands, and serves the newest release of the application without any:
          release <folder>         checks the folder of an application and releases it
          releases                 lists the releases with what changed in each
          back <number>            releases the files of an earlier release again
          export <number> <folder> writes the files of a release into a new folder
          people                   lists everybody who has signed in, with the roles given to them and where they sign in
          give <role> <person>     gives somebody a role
          take <role> <person>     takes a role away
          describe                 writes what the browser can ask for, in OpenAPI
        A person is a name or an id from that list. Somebody has to sign in once before Slipway knows them.
        """;

    /// <returns>What the program ends with: 0 when it was done.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        var words = args.TakeWhile(word => !word.StartsWith('-')).ToArray();
        if (words is ["describe"])
        {
            await Console.Out.WriteLineAsync(await Api.DescribeAsync());
            return 0;
        }

        if (words is not (["release" or "back", _] or ["releases" or "people"] or ["export" or "give" or "take", _, _]))
        {
            return await RefuseAsync(Usage);
        }

        var settings = WebApplication.CreateBuilder(args[words.Length..]).Configuration;
        if (words is ["release", var from])
        {
            return await ReleaseAsync(settings, from);
        }

        var problems = new List<Problem>();
        var application = Settings.Application(settings, problems);
        var address = Settings.Database(settings, problems);
        if (application is null || address is null)
        {
            throw new RefusedApplicationException(problems);
        }

        await using var database = await Database.OpenAsync(address);
        var releases = database.ReleasesOf(application);
        return words switch
        {
            ["releases"] => await ListAsync(releases, application),
            ["export", var number, var to] => await ExportAsync(releases, application, number, to),
            ["back", var number] => await GoBackAsync(settings, releases, application, number),
            _ => await OfPeopleAsync(database, releases, application, words),
        };
    }

    private static Task<int> ReleaseAsync(IConfiguration settings, string folder)
    {
        var (application, files, wrong) = ApplicationFolder.Read(folder);
        return ReleaseAsync(settings, application, files, wrong);
    }

    /// <summary>The earlier release stays what it was, and what ran since then too. Its files become the newest release.</summary>
    private static async Task<int> GoBackAsync(IConfiguration settings, Releases releases, string name, string number)
    {
        if (await FindAsync(releases, number) is not { } release)
        {
            return await RefuseAsync(NoRelease(name, number));
        }

        var (application, wrong) = ApplicationFolder.Read(release.Files);
        return await ReleaseAsync(settings, application, release.Files, wrong);
    }

    /// <param name="wrong">Everything that is wrong with the files. There is no application then.</param>
    private static async Task<int> ReleaseAsync(IConfiguration settings, Application? application, IReadOnlyDictionary<string, string> files, IReadOnlyList<Problem> wrong)
    {
        var problems = wrong.ToList();
        var address = Settings.Database(settings, problems);
        if (application is not null)
        {
            // Or there would be a release that cannot start here.
            Settings.IsFor(settings, application, problems);
            Settings.SignIns(settings, application, problems);
        }

        try
        {
            if (application is null || address is null || problems.Count > 0)
            {
                throw new RefusedApplicationException(problems);
            }

            await using var database = await Database.OpenAsync(address);
            var (newest, before) = await database.ReleaseAsync(application, files);
            await Console.Out.WriteLineAsync(newest == before
                ? $"Release {newest.Number} of {application.Name} has the same files already. Nothing was released."
                : $"{application.Name} has release {newest.Number} now: {Describe(before, newest)}. Whatever is done from now on uses it.");
            return 0;
        }
        catch (RefusedApplicationException refused)
        {
            return await RefuseAsync(string.Join(Environment.NewLine, refused.Problems.Prepend<object>("Nothing was released.")));
        }
    }

    private static async Task<int> ListAsync(Releases releases, string name)
    {
        Release? before = null;
        await foreach (var release in releases.ListAsync())
        {
            await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{release.Number}  {release.At.ToLocalTime():yyyy-MM-dd HH:mm zzz}  {Describe(before, release)}"));
            before = release;
        }

        return before is null ? await RefuseAsync(Release.NothingOf(name)) : 0;
    }

    private static async Task<int> ExportAsync(Releases releases, string application, string number, string folder)
    {
        if (await FindAsync(releases, number) is not { } release)
        {
            return await RefuseAsync(NoRelease(application, number));
        }

        if (ApplicationFolder.Write(folder, release.Files) is { } problem)
        {
            return await RefuseAsync($"{problem}");
        }

        await Console.Out.WriteLineAsync($"The files of release {release.Number} of {application} are in {Path.GetFullPath(folder)}.");
        return 0;
    }

    private static async Task<Release?> FindAsync(Releases releases, string number) =>
        int.TryParse(number, CultureInfo.InvariantCulture, out var one) ? await releases.FindAsync(one) : null;

    private static string NoRelease(string application, string number) => $"{application} has no release \"{number}\". The command releases lists those that it has.";

    /// <param name="before">The release before it, or null when it is the first.</param>
    private static string Describe(Release? before, Release release)
    {
        if (before is null)
        {
            return $"the first, with {release.Files.Count} files";
        }

        var changes = FileChanges.Between(before.Files, release.Files);
        return string.Join("; ", new[] { ("added", changes.Added), ("changed", changes.Changed), ("removed", changes.Removed) }
            .Where(kind => kind.Item2.Count > 0).Select(kind => $"{kind.Item1} {string.Join(", ", kind.Item2)}"));
    }

    private static async Task<int> OfPeopleAsync(Database database, Releases releases, string application, string[] words)
    {
        while (true)
        {
            var release = await releases.NewestAsync();
            var read = Release.Read(application, release);
            var people = database.PeopleOf(read, release!.Number);
            try
            {
                return words is [var command, var role, var name]
                    ? await ChangeAsync(read, people, command == "give", role, name)
                    : await ListAsync(people);
            }
            catch (OldReleaseException)
            {
                // Another one came just now, which can have other roles. Nothing has been done.
            }
        }
    }

    private static async Task<int> ListAsync(People people)
    {
        foreach (var person in await people.ListAsync())
        {
            await Console.Out.WriteLineAsync(Describe(person));
        }

        return 0;
    }

    private static async Task<int> ChangeAsync(Application application, People people, bool give, string role, string name)
    {
        // A role that the application no longer has can still be taken away.
        if (give && !application.Roles.ContainsKey(role))
        {
            return await RefuseAsync($"The application has no role \"{role}\". It has: {string.Join(", ", application.Roles.Keys.Order(StringComparer.Ordinal))}.");
        }

        var found = await people.FindAsync(name);
        if (found is not [var person])
        {
            return await RefuseAsync(found.Count == 0
                ? $"Slipway does not know \"{name}\". Somebody has to sign in once before they can have a role."
                : $"More than one person is called \"{name}\". Say the id of the one you mean:{string.Concat(found.Select(one => $"{Environment.NewLine}{Describe(one)}"))}");
        }

        var changed = give ? await people.GiveAsync(person.Id, role) : await people.TakeAsync(person.Id, role);
        await Console.Out.WriteLineAsync((give, changed) switch
        {
            (true, true) => $"{person.Name} has the role {role} now.",
            (true, false) => $"{person.Name} had the role {role} already.",
            (false, true) => $"{person.Name} no longer has the role {role}.",
            (false, false) => $"{person.Name} did not have the role {role}.",
        });
        return 0;
    }

    private static string Describe(KnownPerson person) =>
        $"{person.Id}  {person.Name}: {(person.Roles.Count == 0 ? "no role given" : string.Join(", ", person.Roles))}  ({person.Issuer})";

    private static async Task<int> RefuseAsync(string why)
    {
        await Console.Error.WriteLineAsync(why);
        return 1;
    }
}
