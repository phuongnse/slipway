using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Slipway.Model.Expressions;

namespace Slipway.Model;

/// <summary>Reads the files of an application, and takes them out of a folder and back into one. This is the one place that says what they look like.</summary>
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
        ("person", FieldType.Person), ("date", FieldType.Date),
    ];

    // Strict, or a letter that is broken would be replaced without a word.
    private static readonly UTF8Encoding _utf8 = new(false, throwOnInvalidBytes: true);

    /// <returns>The application with the text of each of its files by the path in the folder, or everything that is wrong with it.</returns>
    public static (Application? Application, IReadOnlyDictionary<string, string> Files, IReadOnlyList<Problem> Problems) Read(string folder)
    {
        var texts = new Dictionary<string, string>();
        if (!Directory.Exists(folder))
        {
            return (null, texts, [new Problem(ProblemCode.Missing, "", "", $"There is no folder {Path.GetFullPath(folder)}.")]);
        }

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'))
            // A name that begins with a dot is what the computer or git keeps, such as .DS_Store or .git.
            .Where(file => !file.Split('/').Any(part => part.StartsWith('.')))
            .ToList();
        // Each is read once, so the texts are the very ones that were checked.
        var (application, problems) = Read(files, file => texts[file] = TextOf(Path.Combine(folder, file)));
        return (application, texts, problems);
    }

    /// <param name="files">The text of each file, by its path in the folder.</param>
    /// <returns>The application, or everything that is wrong with it.</returns>
    public static (Application? Application, IReadOnlyList<Problem> Problems) Read(IReadOnlyDictionary<string, string> files) => Read(files.Keys, file => files[file]);

    /// <summary>Writes files into a folder, as <see cref="Read(string)"/> gives them.</summary>
    /// <param name="folder">It is made when it is not there, and has to be empty.</param>
    /// <returns>Why nothing was written, or null.</returns>
    public static Problem? Write(string folder, IReadOnlyDictionary<string, string> files)
    {
        if (File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
        {
            return new Problem(ProblemCode.Value, "", "", $"{Path.GetFullPath(folder)} is there and not empty. Name a folder that is not there yet.");
        }

        // No other path is that of a file of an application. One could lead out of the folder.
        if (files.Keys.FirstOrDefault(file => !FileName().IsMatch(file)) is { } other)
        {
            return new Problem(ProblemCode.Unknown, other, "", "An application has no such file.");
        }

        Directory.CreateDirectory(folder);
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, _utf8);
        }

        return null;
    }

    /// <exception cref="DecoderFallbackException">It is not written in UTF-8.</exception>
    private static string TextOf(string path)
    {
        // Not File.ReadAllText: after a byte order mark it decodes in its own way, which is not strict.
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
        return _utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
    }

    private static (Application? Application, IReadOnlyList<Problem> Problems) Read(IEnumerable<string> files, Func<string, string> textOf)
    {
        var reading = new Reading([.. files.Order(StringComparer.Ordinal)], textOf);
        var application = reading.Application();
        return reading.Problems.Count == 0
            ? (application, [])
            : (null, [.. reading.Problems.OrderBy(problem => problem.File, StringComparer.Ordinal)]);
    }

    private sealed partial class Reading(IReadOnlyList<string> files, Func<string, string> textOf)
    {
        // Empty as long as the languages themselves are not said well. Labels are not compared with them then.
        private IReadOnlyList<string> _languages = [];
        private HashSet<string> _entities = [];
        private HashSet<string> _pages = [];
        private HashSet<string> _workflows = [];
        private HashSet<string> _signIns = [];
        private HashSet<string> _roles = [];

        // Each entity whose file is right. What names a field of another would have a second problem for the same mistake.
        private Dictionary<string, Entity> _sound = [];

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
            _workflows = NamesIn("workflows/");
            _signIns = NamesIn("sign-ins/");
            _roles = NamesIn("roles/");
            var entities = Files("entities/", Entity);
            _sound = entities.Where(entity => !Problems.Any(problem => problem.File == $"entities/{entity.Key}.json")).ToDictionary();
            var application = new Application(
                name, _languages, timeZone, entities, Files("workflows/", Workflow), Files("pages/", Page), Files("roles/", Role),
                Files("sign-ins/", SignIn), Files("sites/", Site));
            foreach (var file in files.Where(file => !IsKnown(file)))
            {
                Problems.Add(new Problem(ProblemCode.Unknown, file, "",
                    "An application has no such file. Beside application.json it has .json files in entities, workflows, pages, roles, sign-ins and sites, with names such as import-permit.json."));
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
                FindWrongMembers(application);
                FindRightsThatHideTooMuch(application);
                FindWrongPagesOfRecords(application);
                FindSlowOrders(application);
                FindWrongPlacesOfWorkflows(application);
                FindFieldsWithoutWorkflow(application);
                FindRecordsNobodyCanAdd(application);
                FindSignInsWithoutSite(application);
            }

            return application;
        }

        private SignIn SignIn(JsonPlace file) => file.Object(signIn =>
        {
            var label = signIn.Required("label", Label, _noLabel);
            var belongsTo = signIn.Optional("belongsTo", BelongsTo, null);
            return new SignIn(label, belongsTo, signIn.Optional("role", role =>
            {
                var name = role.Text();
                if (name.Length > 0 && !_roles.Contains(name))
                {
                    role.Say(ProblemCode.Unknown, $"There is no role \"{name}\". It would be the file roles/{name}.json.");
                }
                else if (belongsTo is null)
                {
                    // Where everybody can have an account, everybody would have the role.
                    role.Say(ProblemCode.Value, "A sign-in gives a role only to whoever belongs to something. Say to what with \"belongsTo\".");
                }

                return name;
            }, (string?)null));
        });

        private BelongsTo? BelongsTo(JsonPlace place)
        {
            var before = Problems.Count;
            var found = place.Map((entity, field) =>
            {
                var name = field.Text();
                if (!_entities.Contains(entity))
                {
                    field.Say(ProblemCode.Unknown, $"There is no entity \"{entity}\". It would be the file entities/{entity}.json.");
                }
                else if (name.Length > 0 && _sound.TryGetValue(entity, out var of)
                    && !of.Fields.Any(one => one.Name == name && one is { Type: FieldType.Text, Multiline: false, Required: true, Unique: true }))
                {
                    field.Say(ProblemCode.Value, $"A text of \"{entity}\" that is required and unique belongs here, or a code could stand for no record or for two. \"{name}\" is none.");
                }

                return name;
            });
            if (Problems.Count == before && found.Count != 1)
            {
                place.Say(ProblemCode.Value, "One entity and its field with the code belong here, such as { \"company\": \"code\" }.");
            }

            return found.Select(one => new BelongsTo(one.Key, one.Value)).FirstOrDefault();
        }

        private void FindSignInsWithoutSite(Application application)
        {
            foreach (var name in application.SignIns.Keys.Except(application.Sites.Values.Select(site => site.SignIn)))
            {
                Problems.Add(new Problem(ProblemCode.Value, $"sign-ins/{name}.json", "", $"No site uses this. One does with \"signIn\": \"{name}\"."));
            }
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
        /// A record shows the names of those that it refers to. Where a role may read none of these, it is a mistake. Where
        /// it may read some, the records ask for each.
        /// </summary>
        private void FindReferencesNotToBeRead(Application application)
        {
            foreach (var (name, role) in application.Roles)
            {
                foreach (var (index, grant) in role.Records.Index())
                {
                    foreach (var other in ReferredTo(application.Entities[grant.Entity], grant.IsAbout).Where(other => !application.May([name], RecordAction.Read, other)))
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"roles/{name}.json", $"/records/{index}",
                            $"Records of \"{grant.Entity}\" show those of \"{other}\" that they refer to, and this role may not read them. Let it read \"{other}\" too."));
                    }
                }
            }
        }

        private void FindWrongMembers(Application application)
        {
            var told = new Dictionary<string, string>();
            foreach (var (name, entity) in application.Entities.Where(entity => entity.Value.Members is not null))
            {
                var of = entity.Fields.Single(field => field.Name == entity.Members!.Of).To!;
                if (!told.TryAdd(of, name))
                {
                    Problems.Add(new Problem(ProblemCode.Twice, $"entities/{name}.json", "/members", $"The records of \"{told[of]}\" say already who belongs to those of \"{of}\"."));
                }
            }

            foreach (var (name, role) in application.Roles)
            {
                foreach (var (index, grant) in role.Records.Index())
                {
                    foreach (var to in (grant.Only?.Belongings ?? []).Select(field => field is null ? grant.Entity : application.Entities[grant.Entity].Fields.Single(one => one.Name == field).To!)
                        .Where(to => application.MembersOf(to) is null && !application.SignIns.Values.Any(signIn => signIn.BelongsTo?.Entity == to)).Distinct())
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"roles/{name}.json", $"/records/{index}/only",
                            $"Nothing says who belongs to the records of \"{to}\". An entity does with \"members\": {{ \"person\": ..., \"of\": ... }}, which name a field for a person and one that refers to \"{to}\". A sign-in does with \"belongsTo\": {{ \"{to}\": ... }}, which names a field with a code."));
                    }
                }
            }
        }

        /// <summary>People have to know a record, to find it in a list, and to enter all that it needs.</summary>
        private void FindRightsThatHideTooMuch(Application application)
        {
            foreach (var (name, role) in application.Roles)
            {
                foreach (var (index, grant) in role.Records.Index())
                {
                    var entity = application.Entities[grant.Entity];
                    List<(string Field, string Why)> needed = [];
                    if (grant.May.Contains(RecordAction.Read))
                    {
                        needed.AddRange(entity.ShownBy.Select(field => (field, "people know these records by it")));
                        needed.Add((entity.SortedBy[0], "lists open in the order of it"));
                        needed.AddRange(role.Workflows.Where(workflow => application.Workflows[workflow].Record == grant.Entity)
                            .SelectMany(workflow => application.Workflows[workflow].Asks.Select(ask => (ask.Field, $"the workflow \"{workflow}\" asks for it"))));
                    }

                    if (grant.May.Contains(RecordAction.Create))
                    {
                        needed.AddRange(Needed(entity).Select(field => (field, "nobody can add a record without it")));
                    }

                    foreach (var (field, why) in needed.Where(one => !grant.IsAbout(one.Field)).DistinctBy(one => one.Field))
                    {
                        Problems.Add(new Problem(ProblemCode.Missing, $"roles/{name}.json", $"/records/{index}/fields", $"\"{field}\" is missing here: {why}."));
                    }

                    // The screen asks only for what it shows. What this right leaves out is told above already.
                    var reading = role.Records.Where(other => other.Entity == grant.Entity && other.May.Contains(RecordAction.Read)).ToList();
                    if (grant.May.Contains(RecordAction.Create) && reading.Count > 0)
                    {
                        foreach (var field in Needed(entity).Where(field => grant.IsAbout(field) && !reading.Exists(other => other.IsAbout(field))))
                        {
                            Problems.Add(new Problem(ProblemCode.Missing, $"roles/{name}.json", $"/records/{index}",
                                $"This role may add records of \"{grant.Entity}\" and does not read \"{field}\", without which none can be added. Let a right that reads them name it too."));
                        }
                    }
                }
            }
        }

        /// <summary>The fields and kinds of rows that somebody has to enter to add a record.</summary>
        private static IEnumerable<string> Needed(Entity entity) => entity.Fields.Where(field => field is { Required: true, IsEntered: true }).Select(field => field.Name)
            .Concat(entity.Rows.Where(rows => rows.Required).Select(rows => rows.Name));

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

            var tables = application.Pages.Values.SelectMany(page => page.Content).OfType<Table>().ToList();
            foreach (var (name, _) in application.Pages.Where(page => page.Value.Content[0] is SingleRecord && page.Value.Content[0].Actions.Contains(RecordAction.Create)
                && tables.Where(table => table.Opens == page.Key).ToList() is { Count: > 0 } opening && opening.TrueForAll(table => table.Only is not null)))
            {
                Problems.Add(new Problem(ProblemCode.Value, $"pages/{name}.json", "/content/0/actions",
                    "Nobody can create a record here. Only tables with \"only\" open this page, and a new record could be none of theirs. Let one without \"only\" open it too, or leave out \"create\"."));
            }

            var opened = tables.Select(table => table.Opens).ToHashSet();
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

        private void FindWrongPlacesOfWorkflows(Application application)
        {
            foreach (var (name, page) in application.Pages)
            {
                // A page that shows a record has nothing else on it.
                if (page.Content[0] is SingleRecord part)
                {
                    foreach (var (index, workflow) in part.Workflows.Index().Where(workflow => application.Workflows[workflow.Item].Record != part.Of))
                    {
                        Problems.Add(new Problem(ProblemCode.Value, $"pages/{name}.json", $"/content/0/workflows/{index}",
                            $"The workflow \"{workflow}\" is for records of \"{application.Workflows[workflow].Record}\", and this page shows one of \"{part.Of}\"."));
                    }
                }
            }

            foreach (var (name, role) in application.Roles)
            {
                foreach (var (index, workflow) in role.Workflows.Index().Where(workflow => !application.May([name], RecordAction.Read, application.Workflows[workflow.Item].Record)))
                {
                    Problems.Add(new Problem(ProblemCode.Value, $"roles/{name}.json", $"/workflows/{index}",
                        $"The workflow \"{workflow}\" is for records of \"{application.Workflows[workflow].Record}\", and this role may not read them. Let it read them too."));
                }
            }
        }

        private void FindFieldsWithoutWorkflow(Application application)
        {
            var given = application.Workflows.Values.SelectMany(workflow => workflow.Asks.Select(ask => ask.Field).Concat(workflow.Writes.Keys).Select(field => (workflow.Record, field))
                .Concat(workflow.Creates.SelectMany(made => made.Values.Keys.Select(field => (made.Entity, field))))).ToHashSet();
            foreach (var (name, entity) in application.Entities)
            {
                foreach (var (index, field) in entity.Fields.Index().Where(field => field.Item.WorkflowOnly && !given.Contains((name, field.Item.Name))))
                {
                    Problems.Add(new Problem(ProblemCode.Value, $"entities/{name}.json", $"/fields/{index}",
                        $"Only workflows give \"{field.Name}\" a value, and there is none that asks for it or writes it."));
                }
            }
        }

        /// <summary>A workflow that creates a record gives all that it has to have. Somebody who adds one could not.</summary>
        private void FindRecordsNobodyCanAdd(Application application)
        {
            foreach (var (name, entity) in application.Entities)
            {
                var adding = application.Roles.Keys.Where(role => application.May([role], RecordAction.Create, name)).ToList();
                foreach (var (index, field) in entity.Fields.Index().Where(field => adding.Count > 0 && field.Item is { WorkflowOnly: true, Required: true, Default: null }))
                {
                    Problems.Add(new Problem(ProblemCode.Value, $"entities/{name}.json", $"/fields/{index}",
                        $"The role \"{adding[0]}\" may create these records and could not: \"{field.Name}\" has to have a value, and only workflows give one. Let it begin with a \"default\", which a choice can have, leave out \"required\", or let only workflows create them."));
                }
            }
        }

        private static bool ShowsRecord(Application application, string page) => application.Pages[page].Content[0] is SingleRecord;

        private static IEnumerable<string> ReferredTo(Entity entity) => ReferredTo(entity, _ => true);

        /// <param name="counts">Whether a field or a kind of rows counts, by its name.</param>
        private static IEnumerable<string> ReferredTo(Entity entity, Func<string, bool> counts) =>
            entity.Fields.Where(field => counts(field.Name)).Concat(entity.Rows.Where(rows => counts(rows.Name)).SelectMany(rows => rows.Fields)).Select(field => field.To).OfType<string>().Distinct();

        private static bool IsKnown(string file) =>
            file == Settings || FileName().Match(file).Groups["folder"].Value is "entities/" or "workflows/" or "pages/" or "roles/" or "sign-ins/" or "sites/";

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
                    using var document = JsonDocument.Parse(textOf(file));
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
            var sortable = fields.Where(field => field.Type != FieldType.Person).Take(1).Select(field => field.Name).ToList();
            if (sound && sortable.Count == 0)
            {
                file.Say(ProblemCode.Value, "One field here has to be something else than a person, or nothing says in which order the records are listed.");
            }

            return new Entity(
                label,
                fields,
                entity.Optional("shownBy", shownBy => ShownBy(shownBy, fields), []),
                entity.Optional("sortedBy", sortedBy => SortedBy(sortedBy, fields, sound), sortable),
                entity.Optional("rows", rows => rows.List(kind => Rows(kind, names)), []),
                entity.Optional("updateWhen", condition => sound ? Condition(condition, fields) : null, null))
            {
                Members = entity.Optional("members", members => Members(members, sound ? fields : null), (Members?)null),
            };
        });

        /// <param name="fields">Those of the entity, or null when something is wrong with them.</param>
        private static Members Members(JsonPlace place, IReadOnlyList<Field>? fields) => place.Object(members => new Members(
            members.Required("person", person => MemberField(person, fields, FieldType.Person, "is for a person"), ""),
            members.Required("of", of => MemberField(of, fields, FieldType.Reference, "refers to another record"), ""),
            members.Optional("only", only => Condition(only, fields), null)));

        private static string MemberField(JsonPlace place, IReadOnlyList<Field>? fields, FieldType type, string what)
        {
            var name = FieldOf(place, fields);
            if (fields?.FirstOrDefault(field => field.Name == name) is { } field && field.Type != type)
            {
                place.Say(ProblemCode.Value, $"A field that {what} belongs here, and \"{name}\" is none.");
            }

            return name;
        }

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
                if (name.Length > 0 && !fields.Any(field => field.Name == name && field is { Type: FieldType.Text, Multiline: false } or { Type: FieldType.AutoNumber }))
                {
                    one.Say(ProblemCode.Unknown, $"There is no field \"{name}\" here that is a text of one line or a number that Slipway gives.");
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
            else if (field is { Type: FieldType.Person })
            {
                one.Say(ProblemCode.Value, "Records cannot be sorted by a person.");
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
                Of(FieldType.AutoNumber, "format", Format, null, needed: true),
                Of(FieldType.Text, "multiline", multiline => multiline.YesOrNo(), false, needed: false),
                Rule("workflowOnly"),
                Of(FieldType.Choice, "default", begins => begins.Text(), (string?)null, needed: false));
            FindWrongWayToGetValue(place, field, ofRows);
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

        private static void FindWrongWayToGetValue(JsonPlace place, Field field, bool ofRows)
        {
            if (field.Default is { Length: > 0 } begins && field.Choices.Count > 0 && !field.Choices.Any(choice => choice.Name == begins))
            {
                place.Say(ProblemCode.Unknown, $"The \"default\" here is \"{begins}\", which is none of the choices.");
            }

            if (field is { Unique: true, Default: not null })
            {
                place.Say(ProblemCode.Value, "Every new record begins with the \"default\", so this cannot be \"unique\" too.");
            }

            if (ofRows && (field.WorkflowOnly || field.Type is FieldType.Person or FieldType.Date))
            {
                place.Say(ProblemCode.Value, "Rows have only what people could enter. Only a record itself has persons, dates and what only workflows write.");
            }
            else if (!field.WorkflowOnly && field.Default is not null)
            {
                place.Say(ProblemCode.Value, "Only a field that has \"workflowOnly\" begins with a \"default\". The others are entered.");
            }
            else if (field is { Type: FieldType.Person, WorkflowOnly: false })
            {
                place.Say(ProblemCode.Value, "Nobody enters a person. Say \"workflowOnly\": true here, and let a workflow write currentUser().");
            }
            else if (field is { Type: FieldType.Date, WorkflowOnly: false })
            {
                place.Say(ProblemCode.Value, "Nobody can enter a date yet. Say \"workflowOnly\": true here, and let a workflow write one, such as today().");
            }
        }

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
                return new SingleRecord(of, actions, part.Optional("workflows", workflows => workflows.Set(WorkflowOf), []));
            }

            var opens = part.Optional<string?>("opens", PageOf, null);
            if (opens is not null && actions.Count > 0)
            {
                place.Say(ProblemCode.Value, "A table that opens a page has no \"actions\". Those of that page count.");
            }

            var all = _sound.GetValueOrDefault(of)?.Fields;
            var fields = part.Optional("fields", fields => fields.Set(field => FieldOf(field, all)), [.. (all ?? []).Select(field => field.Name)]);
            var only = part.Optional("only", only => Condition(only, all), null);
            if (only is not null && actions.Contains(RecordAction.Create))
            {
                place.Say(ProblemCode.Value, "A new record could be none of those that this table shows. Let people create them in one without \"only\".");
            }

            return new Table(of, actions, opens, fields, only);
        });

        private Workflow Workflow(JsonPlace file) => file.Object(workflow =>
        {
            var label = workflow.Required("label", Label, _noLabel);
            var record = workflow.Required("record", EntityOf, "");
            var from = _sound.GetValueOrDefault(record);
            var fields = from?.Fields;
            var requires = workflow.Required("requires", condition => Condition(condition, fields), null);
            var given = new HashSet<string>();
            var asks = workflow.Optional("asks", asks => asks.List(ask => ask.Object(one => new Ask(
                one.Required("field", field => Asked(field, fields, given), ""),
                one.Optional("required", required => required.YesOrNo(), false)))), []);
            var writes = workflow.Optional("writes", writes => writes.Map((name, value) => Written(name, value, fields, record, given)), new Dictionary<string, Expression?>());
            var once = new HashSet<(string, string)>();
            var creates = workflow.Optional("creates", creates => creates.List(one => Creation(one, record, from, once)), []);
            if (asks.Count == 0 && writes.Count == 0 && creates.Count == 0)
            {
                file.Say(ProblemCode.Missing, "This workflow does nothing. Say what it \"asks\" for, what it \"writes\" and what it \"creates\", or some of these.");
            }

            // Nobody gets to see it when something is missing in it.
            return new Workflow(label, record, requires!, asks, Right(writes), creates);
        });

        private static Dictionary<string, Expression> Right(IReadOnlyDictionary<string, Expression?> read) => read.ToDictionary(one => one.Key, one => one.Value!);

        /// <param name="record">The entity of the record that the workflow runs on.</param>
        /// <param name="from">The same, or null when nothing is known of it.</param>
        /// <param name="once">The unique fields, each with its entity, in which the workflow has written the record already.</param>
        private Creation Creation(JsonPlace place, string record, Entity? from, HashSet<(string Entity, string Field)> once) => place.Object(creation =>
        {
            var entity = creation.Required("entity", EntityOf, "");
            var made = _sound.GetValueOrDefault(entity);
            var values = creation.Required("values", values => Given(values, made?.Fields, from?.Fields, record, value =>
                value.IsCurrentRecord ? null : "Another record could have the same. Only currentRecord() is another one each time."), new Dictionary<string, Expression?>());
            foreach (var field in (made?.Fields ?? []).Where(field => field.Unique && values.GetValueOrDefault(field.Name)?.IsCurrentRecord == true && !once.Add((entity, field.Name))))
            {
                place.Say(ProblemCode.Twice, $"This workflow creates a record of \"{entity}\" with the same \"{field.Name}\" already, which is unique.");
            }

            var rows = creation.Optional("rows", rows => rows.Map((name, kind) => RowsFrom(name, kind, made, record, from)), new Dictionary<string, RowsFrom>());
            foreach (var kind in (made?.Rows ?? []).Where(kind => kind.Required && !rows.ContainsKey(kind.Name)))
            {
                place.Say(ProblemCode.Missing, $"A record of \"{entity}\" has to have \"{kind.Name}\", and nothing here says from which \"rows\" they are made.");
            }

            return new Creation(entity, Right(values), rows);
        });

        private RowsFrom RowsFrom(string name, JsonPlace place, Entity? made, string record, Entity? from) => place.Object(rows =>
        {
            var kind = made?.Rows.FirstOrDefault(kind => kind.Name == name);
            if (made is not null && kind is null)
            {
                place.Say(ProblemCode.Unknown, $"The record that is created has no rows \"{name}\".");
            }

            var each = rows.Required("each", each =>
            {
                var of = each.Text();
                var there = from?.Rows.FirstOrDefault(kind => kind.Name == of);
                if (of.Length > 0 && from is not null && there is null)
                {
                    each.Say(ProblemCode.Unknown, $"The record that this workflow runs on has no rows \"{of}\".");
                }
                else if (kind is { Required: true } && there is { Required: false })
                {
                    each.Say(ProblemCode.Value, $"There have to be \"{name}\", and a record can be without \"{of}\".");
                }

                return of;
            }, "");
            var fields = from?.Rows.FirstOrDefault(kind => kind.Name == each)?.Fields;
            return new RowsFrom(each, Right(rows.Required("values", values => Given(values, kind?.Fields, fields, record, value =>
                fields!.Any(field => field.Name == value.Field && field.Unique) ? null : "Two rows could have the same. Only a field that is unique in the rows they are made from is another one each time."), new Dictionary<string, Expression?>())));
        });

        /// <summary>Reads what something has that a workflow creates.</summary>
        /// <param name="to">The fields that it has, or null when nothing is known of them.</param>
        /// <param name="from">The fields that the values can name, or null as well.</param>
        /// <param name="again">Says why a value for a unique field could be there already, or nothing when it could not.</param>
        private IReadOnlyDictionary<string, Expression?> Given(
            JsonPlace place, IReadOnlyList<Field>? to, IReadOnlyList<Field>? from, string record, Func<Expression, string?> again)
        {
            var given = place.Map((name, value) =>
            {
                var text = value.Text();
                switch (to?.FirstOrDefault(field => field.Name == name))
                {
                    case null when to is not null:
                        value.Say(ProblemCode.Unknown, $"There is no field \"{name}\" in what is created.");
                        return null;
                    case { Type: FieldType.AutoNumber }:
                        value.Say(ProblemCode.Value, $"Slipway gives \"{name}\" itself.");
                        return null;
                    case { } field when from is not null:
                        var read = Value(value, text, from, record, field);
                        if (field.Unique && read is not null && again(read) is { } why)
                        {
                            value.Say(ProblemCode.Value, $"\"{name}\" is unique. {why}");
                        }

                        return read;
                    default:
                        return null;
                }
            });
            var missing = (to ?? []).Where(field => field is { Required: true, Default: null } && !given.ContainsKey(field.Name)).Select(field => $"\"{field.Name}\"").ToList();
            if (missing.Count > 0)
            {
                place.Say(ProblemCode.Missing, $"What is created has to have a value for {string.Join(", ", missing)}.");
            }

            return given;
        }

        private static string Asked(JsonPlace place, IReadOnlyList<Field>? fields, HashSet<string> given)
        {
            var name = FieldOf(place, fields);
            switch (fields?.FirstOrDefault(field => field.Name == name))
            {
                case { Type: FieldType.AutoNumber }:
                    place.Say(ProblemCode.Value, $"Slipway gives \"{name}\" itself, so nobody is asked for it.");
                    break;
                case { Type: FieldType.Person }:
                    place.Say(ProblemCode.Value, $"Nobody enters a person. Let the workflow write currentUser() in \"{name}\".");
                    break;
                case { Type: FieldType.Date }:
                    place.Say(ProblemCode.Value, $"Nobody can enter a date yet. Let the workflow write one in \"{name}\", such as today().");
                    break;
                case not null when !given.Add(name):
                    place.Say(ProblemCode.Twice, $"This workflow asks for \"{name}\" already.");
                    break;
            }

            return name;
        }

        private Expression? Written(string name, JsonPlace place, IReadOnlyList<Field>? fields, string record, HashSet<string> given)
        {
            var text = place.Text();
            if (fields is null)
            {
                return null;
            }

            switch (fields.FirstOrDefault(field => field.Name == name))
            {
                case null:
                    place.Say(ProblemCode.Unknown, $"There is no field \"{name}\" in the record.");
                    return null;
                case { Type: FieldType.AutoNumber }:
                    place.Say(ProblemCode.Value, $"Slipway gives \"{name}\" itself, once and for good.");
                    return null;
                case { Unique: true }:
                    place.Say(ProblemCode.Value, $"\"{name}\" is unique, and this could be what another record has. Only people can enter another one then, so ask for it.");
                    return null;
                case not null when !given.Add(name):
                    place.Say(ProblemCode.Twice, $"This workflow asks for \"{name}\" already, and cannot write something else there.");
                    return null;
                case var field:
                    return Value(place, text, fields, record, field);
            }
        }

        /// <param name="fields">Those that it can name.</param>
        /// <param name="record">The entity of the record that the workflow runs on.</param>
        /// <param name="to">The field that gets it.</param>
        private Expression? Value(JsonPlace place, string text, IReadOnlyList<Field> fields, string record, Field to) =>
            Expression(place, text, () => Expressions.Expression.Value(text, new Names(fields, record, entity => _sound.GetValueOrDefault(entity)?.Fields), to));

        /// <param name="fields">Those that it can name, or null when they are not known, and nothing can be said about it.</param>
        private static Expression? Condition(JsonPlace place, IReadOnlyList<Field>? fields)
        {
            var text = place.Text();
            return fields is null ? null : Expression(place, text, () => Expressions.Expression.Condition(text, fields));
        }

        private static Expression? Expression(JsonPlace place, string text, Func<Expression> read)
        {
            if (text.Length == 0)
            {
                return null;
            }

            try
            {
                return read();
            }
            catch (ExpressionException problem)
            {
                place.Say(problem.Code, $"{problem.Message} That is at character {problem.At + 1}.");
                return null;
            }
            catch (UnknownEntityException)
            {
                return null;
            }
        }

        /// <param name="fields">Those of the entity, or null when they are not known.</param>
        private static string FieldOf(JsonPlace place, IReadOnlyList<Field>? fields)
        {
            var name = place.Text();
            if (name.Length > 0 && fields?.Any(field => field.Name == name) == false)
            {
                place.Say(ProblemCode.Unknown, $"There is no field \"{name}\" in the record.");
            }

            return name;
        }

        private string WorkflowOf(JsonPlace place)
        {
            var name = place.Text();
            if (name.Length > 0 && !_workflows.Contains(name))
            {
                place.Say(ProblemCode.Unknown, $"There is no workflow \"{name}\". It would be the file workflows/{name}.json.");
            }

            return name;
        }

        private Role Role(JsonPlace file) => file.Object(role => new Role(
            role.Required("records", records => records.List(Grant), []),
            role.Optional("workflows", workflows => workflows.Set(WorkflowOf), [])));

        private Grant Grant(JsonPlace place) => place.Object(grant =>
        {
            var entity = grant.Required("entity", EntityOf, "");
            var about = _sound.GetValueOrDefault(entity);
            return new Grant(
                entity,
                grant.Required("may", may => may.Set(action => action.OneOf(("read", RecordAction.Read), ("create", RecordAction.Create), ("update", RecordAction.Update))), []),
                grant.Optional("only", only => only.Text() is var text && about is not null ? Expression(only, text, () => Expressions.Expression.Right(text, about.Fields, entity)) : null, null),
                grant.Optional<IReadOnlyList<string>?>("fields", fields => fields.Set(field =>
                {
                    var name = field.Text();
                    if (name.Length > 0 && about is not null && !about.Fields.Any(field => field.Name == name) && !about.Rows.Any(rows => rows.Name == name))
                    {
                        field.Say(ProblemCode.Unknown, $"The records of \"{entity}\" have no field and no rows \"{name}\".");
                    }

                    return name;
                }), null));
        });

        private Site Site(JsonPlace file) => file.Object(site => new Site(
            site.Required("label", Label, _noLabel),
            site.Required("signIn", SignInOf, ""),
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

        private string SignInOf(JsonPlace place)
        {
            var name = place.Text();
            if (name.Length > 0 && !_signIns.Contains(name))
            {
                place.Say(ProblemCode.Unknown, $"There is no sign-in \"{name}\". It would be the file sign-ins/{name}.json.");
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

    [GeneratedRegex(@"^(?<folder>([a-z-]+/)?)(?<name>" + NameForm + @")\.json\z", RegexOptions.ExplicitCapture)]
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
