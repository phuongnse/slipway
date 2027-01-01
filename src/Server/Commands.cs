using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// What the program does instead of serving when it is started with words. Most are about who is known, and give and take
/// roles. Whoever has the settings of an installation may do that, so the first person gets a role this way.
/// </summary>
internal static class Commands
{
    private const string Usage = """
        Slipway knows these commands, and serves the application without any:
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

        if (words is not (["people"] or ["give" or "take", _, _]))
        {
            return await RefuseAsync(Usage);
        }

        var settings = WebApplication.CreateBuilder(args[words.Length..]).Configuration;
        var problems = new List<Problem>();
        var application = Settings.Application(settings, problems);
        var address = Settings.Database(settings, problems);
        if (application is null || address is null)
        {
            throw new RefusedApplicationException(problems);
        }

        await using var database = await Database.OpenAsync(address);
        var people = database.PeopleOf(application);
        return words is [var command, var role, var name]
            ? await ChangeAsync(application, people, command == "give", role, name)
            : await ListAsync(people);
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
