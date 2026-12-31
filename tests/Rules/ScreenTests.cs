using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Rules;

/// <summary>Keeps the rule of AGENTS.md about how the screen looks.</summary>
public partial class ScreenTests
{
    [Fact]
    public void No_style_names_a_class_of_Ant_Design()
    {
        var files = Directory.GetFiles(FolderOfTheScreen(), "*", SearchOption.AllDirectories);

        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, file => ClassOfAntDesign().IsMatch(File.ReadAllText(file)));
        Assert.Matches(ClassOfAntDesign(), ".ant-table-cell { padding: 0 }");
        Assert.DoesNotMatch(ClassOfAntDesign(), "import 'antd/dist/reset.css'");
    }

    private static string FolderOfTheScreen([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "web", "src");

    [GeneratedRegex(@"\bant-[a-z]")]
    private static partial Regex ClassOfAntDesign();
}
