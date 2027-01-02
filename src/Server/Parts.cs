using System.Text.Json;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>What people call the parts of an application. It is read from the files themselves, since no Slipway has to understand all of an old release.</summary>
internal static class Parts
{
    private static readonly Dictionary<string, PartKind> _kinds = new()
    {
        ["entities"] = PartKind.Entity,
        ["pages"] = PartKind.Page,
        ["roles"] = PartKind.Role,
        ["sign-ins"] = PartKind.SignIn,
        ["sites"] = PartKind.Site,
        ["workflows"] = PartKind.Workflow,
    };

    /// <param name="before">The release before, or null when this is the first. The parts of that one are not told one by one.</param>
    public static IReadOnlyList<PartChange> Changes(Release release, Release? before, string language)
    {
        if (before is null)
        {
            return [];
        }

        var changes = FileChanges.Between(before.Files, release.Files);
        return [.. Of(changes.Added, PartChanged.Added, release), .. Of(changes.Changed, PartChanged.Changed, release), .. Of(changes.Removed, PartChanged.Removed, before)];

        IEnumerable<PartChange> Of(IReadOnlyList<string> files, PartChanged how, Release of) => files.Select(file => Named(file, of.Files[file], how, language));
    }

    /// <summary>What stands in the way of a release, in the words of the files that have it.</summary>
    /// <param name="files">Those of the releases in which it can stand, the first before the others.</param>
    public static ReleaseProblem Told(Problem problem, string language, params IReadOnlyList<IReadOnlyDictionary<string, string>> files)
    {
        if (problem.Stuck is not { } stuck)
        {
            return new ReleaseProblem(null, $"{problem}");
        }

        var entity = $"entities/{stuck.Entity}.json";
        return new ReleaseProblem(
            new StuckView(
                stuck.Why,
                LabelOf(entity, root => root) ?? stuck.Entity,
                stuck.Rows is null ? null : LabelOf(entity, root => Member(root, "rows", stuck.Rows)) ?? stuck.Rows,
                stuck.Field is null ? null : LabelOf(entity, root => Member(stuck.Rows is null ? root : Member(root, "rows", stuck.Rows), "fields", stuck.Field)) ?? stuck.Field,
                stuck.Count,
                stuck is { Why: StuckWhy.NotARecord, Limit: { } to } ? LabelOf($"entities/{to}.json", root => root) ?? to : stuck.Limit),
            $"{problem}");

        string? LabelOf(string file, Func<JsonElement, JsonElement?> find) => files
            .Select(one => one.TryGetValue(file, out var text) ? Read(text, root => Label(find(root), language)) : null)
            .FirstOrDefault(label => label is not null);
    }

    private static PartChange Named(string file, string text, PartChanged how, string language)
    {
        var (folder, name) = file.Split('/') is [var one, var two] ? (one, Path.GetFileNameWithoutExtension(two)) : ("", file);
        return file == "application.json" ? new PartChange(how, PartKind.Settings, null)
            : _kinds.TryGetValue(folder, out var kind) ? new PartChange(how, kind, Read(text, root => Label(root, language)) ?? name)
            : new PartChange(how, PartKind.Other, file);
    }

    private static JsonElement? Member(JsonElement? of, string list, string name) =>
        of is { ValueKind: JsonValueKind.Object } there && there.TryGetProperty(list, out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.Object && one.TryGetProperty("name", out var own) && own.ValueEquals(name)).Select(one => (JsonElement?)one).FirstOrDefault()
            : null;

    private static string? Label(JsonElement? of, string language)
    {
        if (of is not { ValueKind: JsonValueKind.Object } there || !there.TryGetProperty("label", out var labels) || labels.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var texts = labels.EnumerateObject().Where(label => label.Value.ValueKind == JsonValueKind.String).ToList();
        return texts.Where(label => label.Name == language).Concat(texts).Select(label => label.Value.GetString()).FirstOrDefault();
    }

    private static string? Read(string text, Func<JsonElement, string?> read)
    {
        try
        {
            using var file = JsonDocument.Parse(text);
            return read(file.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal enum PartKind
{
    Entity,
    Page,
    Role,
    SignIn,
    Site,
    Workflow,

    /// <summary>What holds for the whole application.</summary>
    Settings,

    /// <summary>A file that this Slipway does not know.</summary>
    Other,
}

internal enum PartChanged
{
    Added,
    Changed,
    Removed,
}

/// <param name="Label">What people call it, or null for the settings, of which there is one.</param>
internal sealed record PartChange(PartChanged How, PartKind Kind, string? Label);

/// <summary>Why something was not released.</summary>
/// <param name="Stuck">The records that stand in the way, or null when it is something else.</param>
/// <param name="Message">What the command says of it, in English.</param>
internal sealed record ReleaseProblem(StuckView? Stuck, string Message);

/// <summary><see cref="Stuck"/> with what people call everything.</summary>
internal sealed record StuckView(StuckWhy Why, string Entity, string? Rows, string? Field, long? Count, string? Limit);
