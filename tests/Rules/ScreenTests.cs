using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Rules;

/// <summary>How the screen looks is told to Ant Design itself, in web/src/Look.tsx. Styles over its own are why screens differ from each other.</summary>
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
