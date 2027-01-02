using System.Globalization;
using System.Net;
using System.Text;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server;

public sealed class ReleasesTests : IAsyncLifetime
{
    private const string Company = "entities/company.json";
    private const string Officers = "sign-ins/officers.json";

    private const string Code = """{ "name": "code", "label": { "vi": "Mã số", "en": "Code" }, "type": "text", "required": true, "unique": true, "maxLength": 20 }""";
    private const string Name = """{ "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 200 }""";
    private const string Phone = """{ "name": "phone", "label": { "vi": "Điện thoại", "en": "Phone" }, "type": "text", "maxLength": 20 }""";

    private readonly List<string> _folders = [];
    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");

    public async ValueTask DisposeAsync()
    {
        await _slipway.DisposeAsync();
        foreach (var folder in _folders.Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_folder_becomes_the_next_release_and_whatever_is_done_then_uses_it()
    {
        Assert.Contains("Staff", await FirstPageAsync(), StringComparison.Ordinal);
        var folder = With((Company, CompanyWith(Code, Name, Phone)), (Officers, """{ "label": { "vi": "Cán bộ", "en": "Officers" } }"""), ("roles/guest.json", """{ "records": [{ "entity": "company", "may": ["read"] }] }"""));
        File.Delete(Path.Combine(folder, "roles/programme-keeper.json"));

        var (code, output, errors) = await _slipway.ReleaseAsync(folder);

        const string Changes = "added roles/guest.json; changed entities/company.json, sign-ins/officers.json; removed roles/programme-keeper.json";
        Assert.Equal((0, ""), (code, errors));
        Assert.Contains($"release 2 now: {Changes}.", output, StringComparison.Ordinal);
        var releases = await ReleasesAsync();
        Assert.Collection(releases,
            first => Assert.Matches(@"^1  \d{4}-\d\d-\d\d \d\d:\d\d [+-]\d\d:\d\d  the first, with 7 files$", first),
            second => Assert.EndsWith($"  {Changes}", second, StringComparison.Ordinal));
        Assert.Equal(["code", "name", "phone"], await ColumnsAsync());

        // What a person can be given comes from the newest release too.
        await _slipway.RunSqlAsync("INSERT INTO slipway.person VALUES (gen_random_uuid(), 'issuer', '1', 'a')");
        Assert.Equal(0, (await _slipway.CommandAsync("give", "guest", "a")).Code);
        Assert.Equal(1, (await _slipway.CommandAsync("give", "programme-keeper", "a")).Code);

        Assert.Contains("Officers", await FirstPageAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_released_already_is_not_released_again()
    {
        // Written by an editor that puts the mark of UTF-8 before the text, which is no part of it.
        var folder = With();
        var file = Path.Combine(folder, Company);
        await File.WriteAllTextAsync(file, await File.ReadAllTextAsync(file, Cancel), Encoding.UTF8, Cancel);

        var (code, output, _) = await _slipway.ReleaseAsync(folder);

        Assert.Equal(0, code);
        Assert.Contains("Nothing was released.", output, StringComparison.Ordinal);
        Assert.Single(await ReleasesAsync());
    }

    [Fact]
    public async Task Everything_that_is_wrong_is_told_at_once_and_nothing_is_released()
    {
        var folder = With(("application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh", "colour": "red" }"""), (Company, "{"));
        var (code, output, errors) = await Installation.RunAsync("release", folder);
        Assert.Equal((1, ""), (code, output));
        Assert.All(["Nothing was released.", "application.json /colour", Company, "--database"], told => Assert.Contains(told, errors, StringComparison.Ordinal));

        // A release that could not start here would be found out too late.
        (code, _, errors) = await _slipway.CommandAsync("release", With((Company, CompanyWith(Code, Name, Phone))));
        Assert.Equal(1, code);
        Assert.All(["--signIns:officers:address", "--signIns:officers:client", "signIns__officers__secret"], told => Assert.Contains(told, errors, StringComparison.Ordinal));

        (code, _, errors) = await _slipway.ReleaseAsync(With(("application.json", """{ "name": "other", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""")));
        Assert.Equal(1, code);
        Assert.Contains("application.json /name", errors, StringComparison.Ordinal);

        Assert.Single(await ReleasesAsync());
        Assert.Equal(["0"], await _slipway.ReadSqlAsync("SELECT count(*)::text FROM slipway.release WHERE application <> 'permits'"));
    }

    [Fact]
    public async Task A_release_that_would_lose_a_field_is_refused_and_leaves_nothing_behind()
    {
        await AddCompanyAsync("code, name", "'A1', 'First'");

        // The new field alone would do. It must not be there afterwards either.
        var (code, output, errors) = await _slipway.ReleaseAsync(With((Company, CompanyWith(Code, Phone))));

        Assert.Equal((1, ""), (code, output));
        Assert.Contains($"{Company} /fields", errors, StringComparison.Ordinal);
        Assert.Contains("records with a value in \"name\", and the application no longer has it: 1.", errors, StringComparison.Ordinal);
        Assert.Single(await ReleasesAsync());
        Assert.Equal(["code", "name"], await ColumnsAsync());
    }

    [Fact]
    public async Task The_way_back_is_a_release_with_the_files_of_an_earlier_one()
    {
        Assert.Equal(0, (await _slipway.ReleaseAsync(With((Company, CompanyWith(Code, Name, Phone)), (Officers, """{ "label": { "vi": "Cán bộ", "en": "Officers" } }""")))).Code);
        await AddCompanyAsync("code, name", "'A1', 'First'");

        var (code, output, errors) = await _slipway.CommandWithSettingsAsync("back", "1");

        // Nobody has entered a phone, so nothing is lost with it.
        Assert.Equal((0, ""), (code, errors));
        Assert.Contains("release 3 now: changed entities/company.json, sign-ins/officers.json.", output, StringComparison.Ordinal);
        Assert.Equal(["code", "name"], await ColumnsAsync());
        Assert.Equal(["First"], await _slipway.ReadSqlAsync("""SELECT name FROM "app-permits".company"""));
        Assert.Contains("Staff", await FirstPageAsync(), StringComparison.Ordinal);
        Assert.Equal(3, (await ReleasesAsync()).Length);

        (code, output, _) = await _slipway.CommandWithSettingsAsync("back", "1");
        Assert.Equal(0, code);
        Assert.Contains("Nothing was released.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task There_is_no_way_back_that_loses_what_people_have_entered()
    {
        Assert.Equal(0, (await _slipway.ReleaseAsync(With((Company, CompanyWith(Code, Name, Phone))))).Code);
        await AddCompanyAsync("code, name, phone", "'A1', 'First', '123'");
        await AddCompanyAsync("code, name", "'B2', 'Second'");

        var (code, _, errors) = await _slipway.CommandWithSettingsAsync("back", "1");

        Assert.Equal(1, code);
        Assert.Contains("\"phone\", and the application no longer has it: 1.", errors, StringComparison.Ordinal);
        Assert.Equal(["code", "name", "phone"], await ColumnsAsync());
        Assert.Equal(2, (await ReleasesAsync()).Length);

        (code, _, errors) = await _slipway.CommandWithSettingsAsync("back", "7");
        Assert.Equal(1, code);
        Assert.Contains("no release \"7\"", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Where_nothing_is_released_the_list_says_so()
    {
        var (code, output, errors) = await Installation.RunAsync("releases", "--application", "samples/trade-permits", "--database", _slipway.Database);

        Assert.Equal((1, ""), (code, output));
        Assert.Contains("Nothing is released under the name \"samples/trade-permits\"", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_files_of_a_release_come_out_as_they_went_in()
    {
        // Letters of any kind, line ends of Windows and the space at the end stay.
        var folder = With((Company, CompanyWith(Code, Name.Replace("Name", "Tên 名 😀 \\u0041", StringComparison.Ordinal)).Replace(",", ",\r\n\t", StringComparison.Ordinal) + "\n\n "));
        Assert.Equal(0, (await _slipway.ReleaseAsync(folder)).Code);
        var (first, second) = (Nowhere(), Nowhere());

        Assert.Equal(0, (await _slipway.CommandAsync("export", "1", first)).Code);
        Assert.Equal(0, (await _slipway.CommandAsync("export", "2", second)).Code);

        Assert.Equal(await ContentAsync(With()), await ContentAsync(first));
        Assert.Equal(await ContentAsync(folder), await ContentAsync(second));
    }

    [Fact]
    public async Task Files_are_written_only_where_nothing_is_lost()
    {
        var folder = With();
        var before = await ContentAsync(folder);

        var (code, _, errors) = await _slipway.CommandAsync("export", "1", folder);
        Assert.Equal(1, code);
        Assert.Contains("not empty", errors, StringComparison.Ordinal);
        Assert.Equal(before, await ContentAsync(folder));

        foreach (var number in (string[])["2", "first"])
        {
            (code, _, errors) = await _slipway.CommandAsync("export", number, Nowhere());
            Assert.Equal(1, code);
            Assert.Contains($"no release \"{number}\"", errors, StringComparison.Ordinal);
        }
    }

    /// <summary>A newer Slipway may ask for something that an older one did not.</summary>
    [Fact]
    public async Task A_release_that_slipway_no_longer_understands_does_not_run_and_its_files_can_still_be_had()
    {
        await _slipway.RunSqlAsync($$"""INSERT INTO slipway.release (application, number, files) SELECT application, 2, files || '{ "{{Company}}": "{ }" }' FROM slipway.release""");

        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => _slipway.RestartAsync());

        Assert.Contains("export 2", refused.Problems[0].Message, StringComparison.Ordinal);
        Assert.Contains(refused.Problems, problem => problem.File == Company);
        var folder = Nowhere();
        Assert.Equal(0, (await _slipway.CommandAsync("export", "2", folder)).Code);
        Assert.Equal("{ }", await File.ReadAllTextAsync(Path.Combine(folder, Company), Cancel));
    }

    [Fact]
    public async Task Of_releases_at_the_same_moment_each_gets_a_number_of_its_own_and_builds_on_the_one_before()
    {
        var address = await Postgres.NewDatabaseAsync();
        await using var database = await Database.OpenAsync(address, Cancel);
        var folders = Enumerable.Range(0, 5).Select(number => With((Officers, $$"""{ "label": { "vi": "{{number}}", "en": "{{number}}" } }"""))).ToList();

        var released = await Task.WhenAll(folders.Select(folder =>
        {
            var (application, files, _) = ApplicationFolder.Read(folder);
            return database.ReleaseAsync(application!, files, cancel: Cancel);
        }));

        Assert.Equal([1, 2, 3, 4, 5], released.Select(one => one.Newest.Number).Order());
        Assert.All(released, one => Assert.Equal(one.Newest.Number - 1, one.Before?.Number ?? 0));

        // Another application in the same database counts for itself.
        var (other, others, _) = ApplicationFolder.Read(With(("application.json", """{ "name": "other", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""")));
        Assert.Equal(1, (await database.ReleaseAsync(other!, others, cancel: Cancel)).Newest.Number);
        Assert.Equal(5, (await database.ReleasesOf("permits").NewestAsync(Cancel))!.Number);
    }

    private Task AddCompanyAsync(string fields, string values) =>
        _slipway.RunSqlAsync($"INSERT INTO \"app-permits\".company (_id, _version, {fields}) VALUES (gen_random_uuid(), 1, {values})");

    private static string CompanyWith(params string[] fields) =>
        $$"""{ "label": { "vi": "Doanh nghiệp", "en": "Company" }, "sortedBy": ["code"], "fields": [{{string.Join(", ", fields)}}] }""";

    private string With(params (string File, string Content)[] changes)
    {
        var folder = Installation.CopyWith(changes);
        _folders.Add(folder);
        return folder;
    }

    /// <returns>The path of a folder that is not there yet.</returns>
    private string Nowhere()
    {
        var folder = Path.Combine(Path.GetTempPath(), string.Create(CultureInfo.InvariantCulture, $"slipway-{Guid.NewGuid():n}"));
        _folders.Add(folder);
        return folder;
    }

    private async Task<string[]> ReleasesAsync()
    {
        var (code, output, _) = await _slipway.CommandAsync("releases");
        Assert.Equal(0, code);
        return output.TrimEnd().Split(Environment.NewLine);
    }

    private Task<IReadOnlyList<string>> ColumnsAsync() =>
        _slipway.ReadSqlAsync("SELECT column_name::text FROM information_schema.columns WHERE table_schema = 'app-permits' AND table_name = 'company' AND left(column_name, 1) <> '_' ORDER BY 1");

    /// <returns>What the server that runs says first. Nobody is at the address for signing in, so it names the sign-in that cannot be reached.</returns>
    private async Task<string> FirstPageAsync()
    {
        using var browser = new HttpClient { BaseAddress = _slipway.Address, DefaultRequestHeaders = { { "Accept-Language", "en" } } };
        using var answer = await browser.GetAsync("/", Cancel);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        return await answer.Content.ReadAsStringAsync(Cancel);
    }

    private static async Task<List<(string File, string Content)>> ContentAsync(string folder)
    {
        var files = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            files.Add((Path.GetRelativePath(folder, file), Convert.ToBase64String(await File.ReadAllBytesAsync(file, Cancel))));
        }

        return files;
    }
}
