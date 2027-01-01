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
    // a field and " max -9007199254740991".
    private const int LongestName = 40;

    // Their table is called after the entity and them, with a dot between.
    private const int LongestRowsName = 20;

    // What WCAG 2 asks for normal text at level AA.
    private const double LeastContrast = 4.5;

    // PostgreSQL gives every table columns of its own with these names, and takes no second one.
    private static readonly string[] _namesOfPostgres = ["tableoid", "xmin", "cmin", "xmax", "cmax", "ctid"];

    private static readonly (string Name, FieldType Type)[] _types =
    [
        ("text", FieldType.Text), ("integer", FieldType.Integer), ("choice", FieldType.Choice), ("reference", FieldType.Reference), ("autoNumber", FieldType.AutoNumber),
    ];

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

        // Each field that a "sortedBy" names, and where it does.
        private readonly List<(JsonPlace Place, Model.Field Field)> _sorted = [];

        public List<Problem> Problems { get; } = [];

        public Application Application()
        {
            if (!files.Contains(Settings))
            {
                Problems.Add(new Problem(ProblemCode.Missing, Settings, "", "This file is missing. It says the name, the languages and the time zone of the application."));
            }

            var (name, languages, timeZone) = Files("", file => file.Object(settings => (
                settings.Required("name", ApplicationName, ""),
                settings.Required("languages", languages => languages.Set(Language), []),
                settings.Required("timeZone", TimeZone, TimeZoneInfo.Utc)))).GetValueOrDefault("application", ("", [], TimeZoneInfo.Utc));
            // So far every problem is one of application.json. Only one at or under its languages puts them in doubt.
            var doubtful = Problems.Any(problem => $"{problem.Place}/".StartsWith("/languages/", StringComparison.Ordinal));
            _languages = doubtful ? [] : languages;
            // From the names of the files, so that a mistake inside one gives no second problem where it is named.
            _entities = NamesIn("entities/");
            _pages = NamesIn("pages/");
            var application = new Application(name, _languages, timeZone, Files("entities/", Entity), Files("pages/", Page), Files("roles/", Role), Files("sites/", Site));
            foreach (var file in files.Where(file => !IsKnown(file)))
            {
                Problems.Add(new Problem(ProblemCode.Unknown, file, "",
                    "An application has no such file. Beside application.json it has .json files in entities, pages, roles and sites, with names such as import-permit.json."));
            }

            foreach (var file in files.Where(file => FileName().Match(file).Groups["name"].Length > LongestName))
            {
                Problems.Add(new Problem(ProblemCode.Value, file, "", $"The name of a file has at most {LongestName} letters before .json."));
            }

            if (Problems.Count == 0)
            {
                // Only now, since what is missing or misspelt would make references seem wrong that are not.
                FindRecordsWithoutName(application);
                FindReferencesNotToBeRead(application);
                FindWrongPagesOfRecords(application);
                FindSlowOrders(application);
            }

            return application;
        }

        private void FindRecordsWithoutName(Application application)
        {
            var referredTo = application.Entities.Values.SelectMany(ReferredTo).ToHashSet();
            foreach (var name in application.Entities.Where(entity => entity.Value.ShownBy.Count == 0).Select(entity => entity.Key))
            {
                var reasons = application.Pages.Where(page => page.Value.Content[0] is SingleRecord record && record.Of == name)
                    .Select(page => $"The page \"{page.Key}\" shows one of these records, and needs a title.").ToList();
                if (referredTo.Contains(name))
                {
                    reasons.Insert(0, "Other records refer to these, and people have to know them there.");
                }

                if (reasons.Count > 0)
                {
                    Problems.Add(new Problem(ProblemCode.Missing, $"entities/{name}.json", "",
                        $"\"shownBy\" is missing here. {string.Join(' ', reasons)} It lists the fields to show, such as [\"code\", \"name\"]."));
                }
            }
        }

        /// <summary>
        /// A record shows the names of those that it refers to, so whoever may use it could read what they may not. As no
        /// role allows that, no mix of roles does either, and the records need not ask again.
        /// </summary>
        private void FindReferencesNotToBeRead(Application application)
        {
            foreach (var (name, role) in application.Roles)
            {
                foreach (var (index, grant) in role.Records.Index())
                {
                    foreach (var other in ReferredTo(application.Entities[grant.Entity]).Where(other => !application.May([name], RecordAction.Read, other)))
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"roles/{name}.json", $"/records/{index}",
                            $"Records of \"{grant.Entity}\" show those of \"{other}\" that they refer to, and this role may not read them. Let it read \"{other}\" too."));
                    }
                }
            }
        }

        private void FindWrongPagesOfRecords(Application application)
        {
            foreach (var (name, page) in application.Pages)
            {
                foreach (var (index, table) in page.Content.Index().Where(part => part.Item is Table).Select(part => (part.Index, (Table)part.Item)))
                {
                    if (table.Opens is { } opens && (application.Pages[opens].Content[0] is not SingleRecord record || record.Of != table.Of))
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"pages/{name}.json", $"/content/{index}/opens",
                            $"The page \"{opens}\" does not show a record of \"{table.Of}\". One that does has {{ \"show\": \"record\", \"of\": \"{table.Of}\" }} in its content."));
                    }

                    if (table.Actions.Count > 0 && application.Entities[table.Of].Rows.Count > 0)
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"pages/{name}.json", $"/content/{index}/actions",
                            $"Records of \"{table.Of}\" have rows, which need a page of their own to be entered on. Let the table open one with \"opens\", and put the actions there."));
                    }
                }
            }

            foreach (var (name, site) in application.Sites)
            {
                foreach (var (index, page) in site.Pages.Index().Where(page => ShowsRecord(application, page.Item)))
                {
                    Problems.Add(new Problem(ProblemCode.Value, $"sites/{name}.json", $"/pages/{index}",
                        $"The page \"{page}\" shows one record, and a menu cannot say which. Name the page with the table that opens it."));
                }
            }

            var opened = application.Pages.Values.SelectMany(page => page.Content).OfType<Table>().Select(table => table.Opens).ToHashSet();
            foreach (var name in application.Pages.Keys.Where(name => ShowsRecord(application, name) && !opened.Contains(name)))
            {
                Problems.Add(new Problem(ProblemCode.Value, $"pages/{name}.json", "", $"Nobody gets to this page. A table opens it with \"opens\": \"{name}\"."));
            }
        }

        /// <summary>
        /// A list sorted by a required reference goes through the other records in the order of what people see of them,
        /// which takes an index over that.
        /// </summary>
        private void FindSlowOrders(Application application)
        {
            foreach (var (place, field) in _sorted)
            {
                if (field is { Required: true, To: { } to }
                    && !Model.Field.FitInIndex(application.Entities[to].Fields.Where(shown => application.Entities[to].ShownBy.Contains(shown.Name))))
                {
                    place.Say(ProblemCode.Value,
                        $"Records can be sorted by \"{field.Name}\" only when what \"shownBy\" of \"{to}\" lists has at most {Model.Field.LongestInIndex} characters together. Give each text there a \"maxLength\". A number that Slipway gives counts as {NumberFormat.LongestNumber}.");
                }
            }
        }

        private static bool ShowsRecord(Application application, string page) => application.Pages[page].Content[0] is SingleRecord;

        private static IEnumerable<string> ReferredTo(Entity entity) =>
            entity.Fields.Concat(entity.Rows.SelectMany(rows => rows.Fields)).Select(field => field.To).OfType<string>().Distinct();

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
            var label = entity.Required("label", Label, _noLabel);
            var before = Problems.Count;
            var fields = entity.Required("fields", fields => fields.List(field => Field(field, names, ofRows: false)), []);
            var sound = Problems.Count == before;
            return new Entity(
                label,
                fields,
                entity.Optional("shownBy", shownBy => ShownBy(shownBy, fields), []),
                entity.Optional("sortedBy", sortedBy => SortedBy(sortedBy, fields, sound), [.. fields.Take(1).Select(field => field.Name)]),
                entity.Optional("rows", rows => rows.List(kind => Rows(kind, names)), []));
        });

        /// <param name="names">Those of the fields of the entity and of its other rows.</param>
        private RowKind Rows(JsonPlace place, HashSet<string> names) => place.Object(rows =>
        {
            var own = new HashSet<string>();
            return new RowKind(
                rows.Required("name", name => Named(name, "kind of rows", names, LongestRowsName), ""),
                rows.Required("label", Label, _noLabel),
                rows.Required("fields", fields => fields.List(field => Field(field, own, ofRows: true)), []),
                rows.Optional("required", required => required.YesOrNo(), false));
        });

        private IReadOnlyList<string> ShownBy(JsonPlace place, IReadOnlyList<Field> fields)
        {
            var before = Problems.Count;
            var names = place.Set(one =>
            {
                var name = one.Text();
                if (name.Length > 0 && !fields.Any(field => field.Name == name && field.Type is FieldType.Text or FieldType.AutoNumber))
                {
                    one.Say(ProblemCode.Unknown, $"There is no field \"{name}\" here that is a text or a number that Slipway gives.");
                }

                return name;
            });
            if (Problems.Count == before && !fields.Any(field => names.Contains(field.Name) && (field.Required || field.Type == FieldType.AutoNumber)))
            {
                place.Say(ProblemCode.Value, "One of these fields has to be required, or a record could have nothing to show.");
            }

            return names;
        }

        /// <param name="sound">Whether nothing is wrong with the fields. What is would be told a second time here.</param>
        private IReadOnlyList<string> SortedBy(JsonPlace place, IReadOnlyList<Field> fields, bool sound) => place.Set(one =>
        {
            var name = one.Text();
            var field = fields.FirstOrDefault(field => field.Name == name);
            if (name.Length > 0 && field is null)
            {
                one.Say(ProblemCode.Unknown, $"There is no field \"{name}\" here.");
            }
            else if (sound && field is not null && !Model.Field.FitInIndex([field]))
            {
                one.Say(ProblemCode.Value, $"Records can be sorted by \"{name}\" only when it has a \"maxLength\" of at most {Model.Field.LongestInIndex}.");
            }

            if (field is not null)
            {
                _sorted.Add((one, field));
            }

            return name;
        });

        private Field Field(JsonPlace place, HashSet<string> names, bool ofRows) => place.Object(properties =>
        {
            var name = properties.Required("name", name => FieldName(name, names), "");
            var label = properties.Required("label", Label, _noLabel);
            var type = properties.Required("type", type => Type(type, ofRows), null);
            var field = new Field(
                name,
                label,
                type ?? default,
                Rule("required"),
                Rule("unique") || type == FieldType.AutoNumber,
                Of(FieldType.Text, "maxLength", length => length.Count(), (int?)null, needed: false),
                Of(FieldType.Integer, "min", min => min.Whole(), null, needed: true),
                Of(FieldType.Integer, "max", max => max.Whole(), null, needed: true),
                Of(FieldType.Choice, "choices", Choices, [], needed: true),
                Of<string?>(FieldType.Reference, "to", EntityOf, null, needed: true),
                Of(FieldType.AutoNumber, "format", Format, null, needed: true));
            if (type == FieldType.Text && field.Unique && field.MaxLength is null or > Model.Field.LongestInIndex)
            {
                place.Say(ProblemCode.Value, $"A text that is unique needs a \"maxLength\" of at most {Model.Field.LongestInIndex}.");
            }

            if (field.Min > field.Max)
            {
                place.Say(ProblemCode.Value, "\"min\" is more than \"max\" here, so no number would do.");
            }

            // No number is longer, but a text could be that was entered before the field had this type.
            return type == FieldType.AutoNumber ? field with { MaxLength = NumberFormat.LongestNumber } : field;

            bool Rule(string property) => properties.Optional(property, found =>
            {
                if (type != FieldType.AutoNumber)
                {
                    return found.YesOrNo();
                }

                found.Say(ProblemCode.Unknown, $"Slipway gives these numbers itself, one to each new record and none twice, so \"{property}\" says nothing here.");
                return false;
            }, false);

            // A property that only fields of one type have. When the type itself is wrong, nobody knows which belong here.
            T Of<T>(FieldType owner, string property, Func<JsonPlace, T> read, T otherwise, bool needed)
            {
                if (type is null || type == owner)
                {
                    return needed && type is not null ? properties.Required(property, read, otherwise) : properties.Optional(property, read, otherwise);
                }

                return properties.Optional(property, found =>
                {
                    found.Say(ProblemCode.Unknown, $"Only a field of type \"{_types.Single(known => known.Type == owner).Name}\" has \"{property}\".");
                    return otherwise;
                }, otherwise);
            }
        });

        private static NumberFormat? Format(JsonPlace place)
        {
            var text = place.Text();
            var format = NumberFormat.Parse(text);
            if (text.Length > 0 && format is null)
            {
                place.Say(ProblemCode.Value, "A format is a text with one counter in it, such as D-{year}-{0000}. The counter has a zero for each digit, 1 to 9 of them. Only that and {year} can stand in { }, and all of it has at most 40 letters.");
            }

            return format;
        }

        private FieldType? Type(JsonPlace place, bool ofRows)
        {
            var before = Problems.Count;
            var type = place.OneOf<FieldType>(_types);
            if (ofRows && type == FieldType.AutoNumber)
            {
                place.Say(ProblemCode.Value, "Slipway gives numbers to records only, not to their rows.");
            }

            return Problems.Count == before ? type : null;
        }

        private IReadOnlyList<Choice> Choices(JsonPlace place)
        {
            var names = new HashSet<string>();
            return place.List(one => one.Object(choice => new Choice(
                choice.Required("name", name => Named(name, "choice", names), ""),
                choice.Required("label", Label, _noLabel))));
        }

        private static string FieldName(JsonPlace place, HashSet<string> names)
        {
            var name = Named(place, "field", names);
            if (_namesOfPostgres.Contains(name))
            {
                place.Say(ProblemCode.Value, $"The database keeps something of its own under \"{name}\". Give the field another name.");
            }

            return name;
        }

        /// <summary>Reads a name inside a file, which nothing beside it may have too.</summary>
        private static string Named(JsonPlace place, string what, HashSet<string> names, int longest = LongestName)
        {
            var name = place.Text();
            if (name.Length > 0 && (name.Length > longest || !InnerName().IsMatch(name)))
            {
                place.Say(ProblemCode.Value, $"The name of a {what} begins with a small letter and has only letters and digits, such as validFrom, and at most {longest} of them.");
            }
            else if (name.Length > 0 && !names.Add(name))
            {
                place.Say(ProblemCode.Twice, $"Something else here is called \"{name}\" already.");
            }

            return name;
        }

        private Page Page(JsonPlace file) => file.Object(page => new Page(
            page.Required("label", Label, _noLabel),
            page.Required("content", content =>
            {
                var parts = content.List(Part);
                if (parts.Count > 1 && parts.Any(part => part is SingleRecord))
                {
                    content.Say(ProblemCode.Value, "A page that shows a record has nothing else on it.");
                }

                return parts;
            }, [])));

        private Part Part(JsonPlace place) => place.Object<Part>(part =>
        {
            var isRecord = part.Required("show", show => show.OneOf(("table", false), ("record", true)), false);
            var of = part.Required("of", EntityOf, "");
            var actions = part.Optional("actions", actions => actions.Set(action => action.OneOf(("create", RecordAction.Create), ("update", RecordAction.Update))), []);
            if (isRecord)
            {
                return new SingleRecord(of, actions);
            }

            var opens = part.Optional<string?>("opens", PageOf, null);
            if (opens is not null && actions.Count > 0)
            {
                place.Say(ProblemCode.Value, "A table that opens a page has no \"actions\". Those of that page count.");
            }

            return new Table(of, actions, opens);
        });

        private Role Role(JsonPlace file) => file.Object(role => new Role(role.Required("records", records => records.List(record => record.Object(grant => new Grant(
            grant.Required("entity", EntityOf, ""),
            grant.Required("may", may => may.Set(action => action.OneOf(("read", RecordAction.Read), ("create", RecordAction.Create), ("update", RecordAction.Update))), [])))), [])));

        private Site Site(JsonPlace file) => file.Object(site => new Site(
            site.Required("label", Label, _noLabel),
            site.Required("pages", pages => pages.Set(PageOf), []),
            site.Optional("theme", theme => theme.Object(looks => new Theme(looks.Required("color", Color, ""))), (Theme?)null)));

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

        private static TimeZoneInfo TimeZone(JsonPlace place)
        {
            var name = place.Text();
            // The names of Windows can be found too, and they are not what a file is to say.
            if (name.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) && zone.HasIanaId)
            {
                return zone;
            }

            if (name.Length > 0)
            {
                place.Say(ProblemCode.Value, "There is no such time zone. It is written as a part of the world and a city, such as Asia/Ho_Chi_Minh.");
            }

            return TimeZoneInfo.Utc;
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
    private static partial Regex InnerName();

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex ColorCode();

    [GeneratedRegex(@"^[a-z]{2}\z")]
    private static partial Regex LanguageCode();
}
