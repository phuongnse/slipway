using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Slipway.Model;

/// <summary>Reads the folder of an application. This is the one place that says what its files look like.</summary>
public static partial class ApplicationFolder
{
    private const string Settings = "application.json";

    // The name of an application and that of a file. None of its letters can end the quotes of a name in SQL.
    private const string NameForm = "[a-z][a-z0-9]*(-[a-z0-9]+)*";

    // PostgreSQL cuts a name after 63 bytes without a word, and the longest that Slipway gives there is that of a rule:
    // a field and " maxLength 2147483647".
    private const int LongestName = 40;

    // PostgreSQL keeps the values of a unique field in an index, where one has at most some 2,700 bytes.
    private const int LongestUnique = 500;

    // What WCAG 2 asks for normal text at level AA.
    private const double LeastContrast = 4.5;

    // PostgreSQL gives every table columns of its own with these names, and takes no second one.
    private static readonly string[] _namesOfPostgres = ["tableoid", "xmin", "cmin", "xmax", "cmax", "ctid"];

    // Strict, or a letter that is broken would be replaced without a word.
    private static readonly UTF8Encoding _utf8 = new(false, throwOnInvalidBytes: true);

    /// <returns>The application, or everything that is wrong with it.</returns>
    public static (Application? Application, IReadOnlyList<Problem> Problems) Read(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return (null, [new Problem(ProblemCode.Missing, "", "", $"There is no folder {Path.GetFullPath(folder)}.")]);
        }

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'))
            // A name that begins with a dot is what the computer or git keeps, such as .DS_Store or .git.
            .Where(file => !file.Split('/').Any(part => part.StartsWith('.')))
            .Order(StringComparer.Ordinal).ToList();
        var reading = new Reading(folder, files);
        var application = reading.Application();
        return reading.Problems.Count == 0
            ? (application, [])
            : (null, [.. reading.Problems.OrderBy(problem => problem.File, StringComparer.Ordinal)]);
    }

    private sealed partial class Reading(string folder, IReadOnlyList<string> files)
    {
        // Empty as long as the languages themselves are not said well. Labels are not compared with them then.
        private IReadOnlyList<string> _languages = [];
        private HashSet<string> _entities = [];
        private HashSet<string> _pages = [];

        public List<Problem> Problems { get; } = [];

        public Application Application()
        {
            if (!files.Contains(Settings))
            {
                Problems.Add(new Problem(ProblemCode.Missing, Settings, "", "This file is missing. It says the name and the languages of the application."));
            }

            var (name, languages) = Files("", file => file.Object(settings => (
                settings.Required("name", ApplicationName, ""),
                settings.Required("languages", languages => languages.Set(Language), [])))).GetValueOrDefault("application", ("", []));
            // So far every problem is one of application.json. Only one at or under its languages puts them in doubt.
            var doubtful = Problems.Any(problem => $"{problem.Place}/".StartsWith("/languages/", StringComparison.Ordinal));
            _languages = doubtful ? [] : languages;
            // From the names of the files, so that a mistake inside one gives no second problem where it is named.
            _entities = NamesIn("entities/");
            _pages = NamesIn("pages/");
            var application = new Application(name, _languages, Files("entities/", Entity), Files("pages/", Page), Files("roles/", Role), Files("sites/", Site));
            foreach (var file in files.Where(file => !IsKnown(file)))
            {
                Problems.Add(new Problem(ProblemCode.Unknown, file, "",
                    "An application has no such file. Beside application.json it has .json files in entities, pages, roles and sites, with names such as import-permit.json."));
            }

            foreach (var file in files.Where(file => FileName().Match(file).Groups["name"].Length > LongestName))
            {
                Problems.Add(new Problem(ProblemCode.Value, file, "", $"The name of a file has at most {LongestName} letters before .json."));
            }

            return application;
        }

        private static bool IsKnown(string file) =>
            file == Settings || FileName().Match(file).Groups["folder"].Value is "entities/" or "pages/" or "roles/" or "sites/";

        private HashSet<string> NamesIn(string within) =>
            [.. files.Select(file => FileName().Match(file)).Where(match => match.Groups["folder"].Value == within).Select(match => match.Groups["name"].Value)];

        /// <summary>Reads each file of a folder that is JSON.</summary>
        private Dictionary<string, T> Files<T>(string within, Func<JsonPlace, T> read)
        {
            var found = new Dictionary<string, T>();
            foreach (var file in files.Where(IsKnown))
            {
                var match = FileName().Match(file);
                if (match.Groups["folder"].Value != within)
                {
                    continue;
                }

                try
                {
                    // Not File.ReadAllText: after a byte order mark it decodes in its own way, which is not strict.
                    ReadOnlySpan<byte> bytes = File.ReadAllBytes(Path.Combine(folder, file));
                    var text = _utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
                    using var document = JsonDocument.Parse(text);
                    found.Add(match.Groups["name"].Value, read(new JsonPlace(document.RootElement, file, "", Problems)));
                }
                catch (JsonException problem)
                {
                    Problems.Add(new Problem(ProblemCode.Json, file, "", $"Line {problem.LineNumber + 1} is not JSON."));
                }
                catch (DecoderFallbackException)
                {
                    Problems.Add(new Problem(ProblemCode.Json, file, "", "This file is not written in UTF-8."));
                }
            }

            return found;
        }

        private Entity Entity(JsonPlace file) => file.Object(entity =>
        {
            var names = new HashSet<string>();
            return new Entity(
                entity.Required("label", Label, _noLabel),
                entity.Required("fields", fields => fields.List(field => Field(field, names)), []));
        });

        private Field Field(JsonPlace place, HashSet<string> names) => place.Object(properties =>
        {
            var field = new Field(
                properties.Required("name", name => Named(name, names), ""),
                properties.Required("label", Label, _noLabel),
                properties.Required("type", type => type.OneOf(("text", FieldType.Text)), default),
                properties.Optional("required", required => required.YesOrNo(), false),
                properties.Optional("unique", unique => unique.YesOrNo(), false),
                properties.Optional("maxLength", length => length.Count(), (int?)null));
            if (field.Unique && field.MaxLength is null or > LongestUnique)
            {
                place.Say(ProblemCode.Value, $"A field that is unique needs a \"maxLength\" of at most {LongestUnique}.");
            }

            return field;
        });

        private static string Named(JsonPlace place, HashSet<string> names)
        {
            var name = place.Text();
            if (name.Length > 0 && (name.Length > LongestName || !FieldName().IsMatch(name)))
            {
                place.Say(ProblemCode.Value, $"The name of a field begins with a small letter and has only letters and digits, such as validFrom, and at most {LongestName} of them.");
            }
            else if (_namesOfPostgres.Contains(name))
            {
                place.Say(ProblemCode.Value, $"The database keeps something of its own under \"{name}\". Give the field another name.");
            }
            else if (name.Length > 0 && !names.Add(name))
            {
                place.Say(ProblemCode.Twice, $"Another field is called \"{name}\" already.");
            }

            return name;
        }

        private Page Page(JsonPlace file) => file.Object(page => new Page(
            page.Required("label", Label, _noLabel),
            page.Required("content", content => content.List(Table), [])));

        private Table Table(JsonPlace part) => part.Object(table =>
        {
            table.Required("show", show => show.OneOf(("table", true)), true);
            return new Table(
                table.Required("of", EntityOf, ""),
                table.Optional("actions", actions => actions.Set(action => action.OneOf(("create", RecordAction.Create), ("update", RecordAction.Update))), []));
        });

        private Role Role(JsonPlace file) => file.Object(role => new Role(role.Required("records", records => records.List(record => record.Object(grant => new Grant(
            grant.Required("entity", EntityOf, ""),
            grant.Required("may", may => may.Set(action => action.OneOf(("read", RecordAction.Read), ("create", RecordAction.Create), ("update", RecordAction.Update))), [])))), [])));

        private Site Site(JsonPlace file) => file.Object(site => new Site(
            site.Required("label", Label, _noLabel),
            site.Required("pages", pages => pages.Set(PageOf), []),
            site.Required("theme", theme => theme.Object(looks => new Theme(looks.Required("color", Color, ""))), new Theme(""))));

        private string PageOf(JsonPlace place)
        {
            var name = place.Text();
            if (name.Length > 0 && !_pages.Contains(name))
            {
                place.Say(ProblemCode.Unknown, $"There is no page \"{name}\". It would be the file pages/{name}.json.");
            }

            return name;
        }

        private static string Color(JsonPlace place)
        {
            var color = place.Text();
            if (color.Length > 0 && !ColorCode().IsMatch(color))
            {
                place.Say(ProblemCode.Value, "A color is written as # and six digits from 0 to f, such as #453b8f.");
            }
            else if (color.Length > 0 && ContrastWithWhite(color) < LeastContrast)
            {
                place.Say(ProblemCode.Value, $"White text on {color} is hard to read. Take a darker color.");
            }

            return color;
        }

        /// <summary>How well white and a color can be read on each other, from 1 to 21, as WCAG 2 measures it.</summary>
        private static double ContrastWithWhite(string color)
        {
            var light = (0.2126 * Part(1)) + (0.7152 * Part(3)) + (0.0722 * Part(5));
            return 1.05 / (light + 0.05);

            double Part(int start)
            {
                var part = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
                return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
            }
        }

        private string EntityOf(JsonPlace place)
        {
            var name = place.Text();
            if (name.Length > 0 && !_entities.Contains(name))
            {
                place.Say(ProblemCode.Unknown, $"There is no entity \"{name}\". It would be the file entities/{name}.json.");
            }

            return name;
        }

        private static string ApplicationName(JsonPlace place)
        {
            var name = place.Text();
            if (name.Length > 0 && (name.Length > LongestName || !Name().IsMatch(name)))
            {
                place.Say(ProblemCode.Value, $"The name of an application begins with a small letter and has only small letters and digits, with - between words, such as trade-permits, and at most {LongestName} of them.");
            }

            return name;
        }

        private static string Language(JsonPlace place)
        {
            var language = place.Text();
            if (language.Length > 0 && !LanguageCode().IsMatch(language))
            {
                place.Say(ProblemCode.Value, "A language is written with its two letters, such as vi or en.");
            }

            return language;
        }

        private IReadOnlyDictionary<string, string> Label(JsonPlace place) => _languages.Count == 0 ? _noLabel : place.Object(label =>
            _languages.ToDictionary(language => language, language => label.Required(language, text => text.Text(), "")));
    }

    private static readonly IReadOnlyDictionary<string, string> _noLabel = new Dictionary<string, string>();

    [GeneratedRegex(@"^(?<folder>([a-z]+/)?)(?<name>" + NameForm + @")\.json\z", RegexOptions.ExplicitCapture)]
    private static partial Regex FileName();

    [GeneratedRegex("^" + NameForm + @"\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"^[a-z][a-zA-Z0-9]*\z")]
    private static partial Regex FieldName();

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex ColorCode();

    [GeneratedRegex(@"^[a-z]{2}\z")]
    private static partial Regex LanguageCode();
}
