using System.Text.Json;

namespace Slipway.Tests.Server;

public sealed class CommandsTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task A_role_is_given_and_taken_and_doing_that_twice_changes_nothing_more()
    {
        await KnowAsync("a", "b");

        await DoneAsync("give", "programme-keeper", "b");
        await DoneAsync("give", "officer", "b");
        await DoneAsync("give", "officer", "b");
        Assert.Equal(["a: no role given", "b: officer, programme-keeper"], await PeopleAsync());

        await DoneAsync("take", "officer", "b");
        await DoneAsync("take", "officer", "b");
        Assert.Equal(["a: no role given", "b: programme-keeper"], await PeopleAsync());
    }

    [Fact]
    public async Task A_right_in_studio_is_allowed_and_taken_also_while_no_release_can_be_used()
    {
        await KnowAsync("a", "b");
        await _slipway.RunSqlAsync("UPDATE slipway.release SET files = '{}'");

        await DoneAsync("allow", "release", "b");
        await DoneAsync("allow", "change", "b");
        await DoneAsync("allow", "change", "b");
        Assert.Equal(["a: no role given", "b: no role given; in Studio: change, release"], await PeopleAsync());

        await DoneAsync("disallow", "release", "b");
        Assert.Equal(["a: no role given", "b: no role given; in Studio: change"], await PeopleAsync());

        Assert.Contains("change, release", await RefusedAsync("allow", "programme-keeper", "b"), StringComparison.Ordinal);
        Assert.Contains("\"c\"", await RefusedAsync("allow", "change", "c"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Of_two_people_with_the_same_name_the_id_says_who_is_meant()
    {
        await KnowAsync("a", "a");

        var errors = await RefusedAsync("give", "officer", "a");

        // The second line of the answer, since the first says what is wrong.
        var id = errors.Split(Environment.NewLine)[1].Split(' ')[0];
        await DoneAsync("give", "officer", id);
        Assert.Contains($"{id}  a: officer", await DoneAsync("people"), StringComparison.Ordinal);
        Assert.Contains("  a: no role given", await DoneAsync("people"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Who_vouches_for_somebody_is_told_so_that_people_with_the_same_name_can_be_told_apart()
    {
        await KnowAsync("a");
        await _slipway.RunSqlAsync("INSERT INTO slipway.person VALUES (gen_random_uuid(), 'https://example.com', '1', 'a')");

        var people = (await DoneAsync("people")).Split(Environment.NewLine);

        Assert.Single(people, line => line.EndsWith("  a: no role given  (issuer)", StringComparison.Ordinal));
        Assert.Single(people, line => line.EndsWith("  a: no role given  (https://example.com)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_a_command_does_not_know_is_told()
    {
        await KnowAsync("a");

        Assert.Contains("officer, programme-keeper", await RefusedAsync("give", "stranger", "a"), StringComparison.Ordinal);
        Assert.Contains("\"b\"", await RefusedAsync("give", "officer", "b"), StringComparison.Ordinal);
        Assert.Contains("give <role> <person>", await RefusedAsync("give", "officer"), StringComparison.Ordinal);
        Assert.Contains("give <role> <person>", await RefusedAsync("grant", "officer", "a"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_role_that_the_application_no_longer_has_can_be_taken()
    {
        await KnowAsync("a");
        await _slipway.RunSqlAsync("INSERT INTO slipway.person_role SELECT id, 'permits', 'stranger' FROM slipway.person");

        await DoneAsync("take", "stranger", "a");

        Assert.Equal(["a: no role given"], await PeopleAsync());
    }

    [Fact]
    public async Task Without_its_settings_a_command_does_nothing()
    {
        var (code, _, errors) = await Installation.RunAsync("people");

        Assert.Equal(1, code);
        Assert.Contains("--application", errors, StringComparison.Ordinal);
        Assert.Contains("--database", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_browser_can_ask_for_is_described_without_an_installation()
    {
        var (code, output, _) = await Installation.RunAsync("describe");

        Assert.Equal(0, code);
        using var described = JsonDocument.Parse(output);
        Assert.True(described.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("SiteView", out _));
    }

    /// <summary>As if people with these names had signed in.</summary>
    private Task KnowAsync(params string[] names) => _slipway.RunSqlAsync(string.Concat(names.Select((name, number) =>
        $"INSERT INTO slipway.person VALUES (gen_random_uuid(), 'issuer', '{number}', '{name}');")));

    /// <returns>Everybody who is known, without their ids.</returns>
    private async Task<IEnumerable<string>> PeopleAsync() => (await DoneAsync("people")).Split(Environment.NewLine).Select(line => line.Split("  ")[1]);

    private async Task<string> DoneAsync(params string[] words)
    {
        var (code, output, errors) = await _slipway.CommandAsync(words);
        Assert.Equal((0, ""), (code, errors));
        return output.TrimEnd();
    }

    private async Task<string> RefusedAsync(params string[] words)
    {
        var (code, output, errors) = await _slipway.CommandAsync(words);
        Assert.Equal((1, ""), (code, output));
        return errors;
    }
}
