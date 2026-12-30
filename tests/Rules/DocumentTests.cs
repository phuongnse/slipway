using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Rules;

/// <summary>The table in AGENTS.md is where people and agents look up what solves a problem today, so it must be true.</summary>
public partial class DocumentTests
{
    private static readonly string _root = FindRoot();

    /// <summary>The rows of "What does what", each with its paths.</summary>
    private static readonly string[][] _jobs = [.. File.ReadAllText(Path.Combine(_root, "AGENTS.md"))
        .Split("\n## What does what\n")[1].Split("\n## ")[0].Split('\n')
        .Where(line => line.StartsWith('|')).Skip(2)
        .Select(row => Quoted().Matches(row.Split('|')[2]).Select(match => match.Groups[1].Value).ToArray())];

    [Fact]
    public void Every_file_has_exactly_one_job()
    {
        Assert.Empty(WithoutOneJob(ListFiles(), _jobs));
        Assert.Equal(["new/a", "twice/b"], WithoutOneJob(["src/a", "new/a", "twice/b"], [["src/"], ["twice/"], ["twice/b"]]));
    }

    [Fact]
    public void Every_path_in_the_table_exists() =>
        Assert.DoesNotContain(_jobs.SelectMany(paths => paths), path => !Path.Exists(Path.Combine(_root, path)));

    private static IEnumerable<string> WithoutOneJob(IEnumerable<string> files, string[][] jobs) => files.Where(file =>
        jobs.Count(paths => paths.Any(path => path == file || (path.EndsWith('/') && file.StartsWith(path, StringComparison.Ordinal)))) != 1);

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Slipway.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The tests run outside the repository.");
        }

        return folder.FullName;
    }

    /// <summary>The files of the repository, with new ones that git does not ignore.</summary>
    private static IEnumerable<string> ListFiles()
    {
        var start = new ProcessStartInfo("git", ["ls-files", "-co", "--exclude-standard", "-z"]) { WorkingDirectory = _root, RedirectStandardOutput = true };
        using var git = Process.Start(start)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(file => File.Exists(Path.Combine(_root, file)));
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Quoted();
}
