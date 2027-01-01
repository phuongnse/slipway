using System.Text.Json;

namespace Slipway.Model;

/// <summary>
/// A value in a file. Reading it never stops: what is wrong is added to the problems and something empty is read
/// instead, so that one reading finds all of them. Nobody gets to see what was read once there is a problem.
/// </summary>
internal sealed class JsonPlace(JsonElement value, string file, string place, List<Problem> problems)
{
    /// <summary>Beyond this, JavaScript no longer holds every whole number, and a browser would show another one.</summary>
    public const long MostWhole = 9007199254740991;

    public void Say(ProblemCode code, string message) => problems.Add(new Problem(code, file, place, message));

    /// <summary>Reads an object by asking for its properties. Those that nobody asked for are unknown.</summary>
    public T Object<T>(Func<Properties, T> read)
    {
        var properties = new Dictionary<string, JsonPlace>();
        if (value.ValueKind != JsonValueKind.Object)
        {
            Say(ProblemCode.Value, "An object belongs here, in { }.");
        }
        else
        {
            foreach (var property in value.EnumerateObject())
            {
                if (Decoded(() => property.Name) is not { } name)
                {
                    continue;
                }

                var found = new JsonPlace(property.Value, file, $"{place}/{Escaped(name)}", problems);
                if (!properties.TryAdd(name, found))
                {
                    found.Say(ProblemCode.Twice, $"\"{name}\" is here twice.");
                }
            }
        }

        var asked = new Properties(this, properties, value.ValueKind == JsonValueKind.Object);
        var result = read(asked);
        asked.RefuseOthers();
        return result;
    }

    /// <summary>Reads a list that is not empty.</summary>
    public IReadOnlyList<T> List<T>(Func<JsonPlace, T> read)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            Say(ProblemCode.Value, "A list with something in it belongs here, in [ ].");
            return [];
        }

        return [.. value.EnumerateArray().Select((item, index) => read(new JsonPlace(item, file, $"{place}/{index}", problems)))];
    }

    /// <summary>Reads a list in which nothing may be twice.</summary>
    public IReadOnlyList<T> Set<T>(Func<JsonPlace, T> read)
    {
        var seen = new HashSet<T>();
        return List(item =>
        {
            var before = problems.Count;
            var one = read(item);
            // What is wrong was read as something else, which nobody wrote and which repeats nothing.
            if (problems.Count == before && !seen.Add(one))
            {
                item.Say(ProblemCode.Twice, "This is in the list already.");
            }

            return one;
        });
    }

    /// <summary>Reads an object whose properties have names that the application itself gives.</summary>
    public IReadOnlyDictionary<string, T> Map<T>(Func<string, JsonPlace, T> read) => Object(properties => properties.All(read));

    public string Text()
    {
        var text = Written();
        if (text is not null && string.IsNullOrWhiteSpace(text))
        {
            Say(ProblemCode.Value, "A text that is not empty belongs here, in \" \".");
            return "";
        }

        return text ?? "";
    }

    public bool YesOrNo()
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            Say(ProblemCode.Value, "true or false belongs here.");
        }

        return value.ValueKind == JsonValueKind.True;
    }

    public int Count()
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count > 0)
        {
            return count;
        }

        Say(ProblemCode.Value, "A whole number from 1 belongs here.");
        return 1;
    }

    /// <returns>A whole number, or null when it is none.</returns>
    public long? Whole()
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number is >= -MostWhole and <= MostWhole)
        {
            return number;
        }

        Say(ProblemCode.Value, $"A whole number from {-MostWhole} to {MostWhole} belongs here.");
        return null;
    }

    public T OneOf<T>(params ReadOnlySpan<(string Name, T Value)> choices)
    {
        var text = Written();
        foreach (var choice in choices)
        {
            if (text == choice.Name)
            {
                return choice.Value;
            }
        }

        if (text is null)
        {
            return choices[0].Value;
        }

        var names = new List<string>();
        foreach (var choice in choices)
        {
            names.Add($"\"{choice.Name}\"");
        }

        Say(ProblemCode.Value, $"{string.Join(" or ", names)} belongs here.");
        return choices[0].Value;
    }

    /// <returns>The text that is written here, "" when it is none, or null when it cannot be read.</returns>
    private string? Written() => value.ValueKind == JsonValueKind.String ? Decoded(() => value.GetString()!) : "";

    /// <summary>JSON can name half a character, such as \ud800, which no text can hold. That is said here.</summary>
    private string? Decoded(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            Say(ProblemCode.Json, "There is half a character here, such as \\ud800, which no text can hold.");
            return null;
        }
    }

    private static string Escaped(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    internal sealed class Properties(JsonPlace owner, Dictionary<string, JsonPlace> all, bool isObject)
    {
        private readonly HashSet<string> _asked = [];

        /// <summary>A property that has to be there.</summary>
        public T Required<T>(string name, Func<JsonPlace, T> read, T otherwise)
        {
            // An object that is none has one problem, and not one more for each property.
            if (isObject && !all.ContainsKey(name))
            {
                owner.Say(ProblemCode.Missing, $"\"{name}\" is missing here.");
            }

            return Optional(name, read, otherwise);
        }

        public T Optional<T>(string name, Func<JsonPlace, T> read, T otherwise)
        {
            _asked.Add(name);
            return all.TryGetValue(name, out var found) ? read(found) : otherwise;
        }

        public IReadOnlyDictionary<string, T> All<T>(Func<string, JsonPlace, T> read)
        {
            _asked.UnionWith(all.Keys);
            return all.ToDictionary(property => property.Key, property => read(property.Key, property.Value));
        }

        public void RefuseOthers()
        {
            foreach (var (name, found) in all.Where(property => !_asked.Contains(property.Key)))
            {
                found.Say(ProblemCode.Unknown, $"Nothing here is called \"{name}\".");
            }
        }
    }
}
