namespace Slipway.Tests.Server;

public sealed class CommandsTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task People_are_listed_with_their_roles_and_a_role_is_given_and_taken_once()
    {
        await KnowAsync("a", "b");

        Assert.Equal("b has the role officer now.", await DoneAsync("give", "officer", "b"));
        Assert.Equal("b had the role officer already.", await DoneAsync("give", "officer", "b"));
        await DoneAsync("give", "programme-keeper", "b");
        Assert.Equal(["a: no role", "b: officer, programme-keeper"], (await DoneAsync("people")).Split(Environment.NewLine).Select(line => line.Split("  ")[1]));
        Assert.Equal("b no longer has the role officer.", await DoneAsync("take", "officer", "b"));
        Assert.Equal("b did not have the role officer.", await DoneAsync("take", "officer", "b"));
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
        Assert.Contains("  a: no role", await DoneAsync("people"), StringComparison.Ordinal);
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
        await _slipway.RunSqlAsync("INSERT INTO slipway.person_role SELECT id, 'trade-permits', 'stranger' FROM slipway.person");

        Assert.Equal("a no longer has the role stranger.", await DoneAsync("take", "stranger", "a"));
    }

    [Fact]
    public async Task Without_its_settings_a_command_does_nothing()
    {
        var (code, _, errors) = await Installation.RunAsync("people");

        Assert.Equal(1, code);
        Assert.Contains("--application", errors, StringComparison.Ordinal);
        Assert.Contains("--database", errors, StringComparison.Ordinal);
    }

    /// <summary>As if people with these names had signed in.</summary>
    private Task KnowAsync(params string[] names) => _slipway.RunSqlAsync(string.Concat(names.Select((name, number) =>
        $"INSERT INTO slipway.person VALUES (gen_random_uuid(), 'issuer', '{number}', '{name}');")));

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
