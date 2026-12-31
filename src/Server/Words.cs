using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// The words of the pages that the server writes itself. The browser's part has its own, in web/src/words/. A page is
/// in the language of the browser when Slipway speaks it, else in the first language of the application when Slipway
/// speaks that, and else in English.
/// </summary>
internal sealed record Words
{
    private static readonly Words _english = new()
    {
        Language = "en",
        NoPage = "There is no such page.",
        SignInFailed = "Signing in did not work.",
        SignInUnreachable = "The sign-in cannot be reached.",
        ToFirstPage = "Go to the first page",
        Again = "Try again",
    };

    private static readonly Words _vietnamese = new()
    {
        Language = "vi",
        NoPage = "Không có trang này.",
        SignInFailed = "Đăng nhập không thành công.",
        SignInUnreachable = "Không kết nối được với hệ thống đăng nhập.",
        ToFirstPage = "Về trang đầu",
        Again = "Thử lại",
    };

    /// <summary>The language of the page, which is the one that Slipway has words in.</summary>
    public required string Language { get; init; }

    public required string NoPage { get; init; }

    public required string SignInFailed { get; init; }

    public required string SignInUnreachable { get; init; }

    public required string ToFirstPage { get; init; }

    public required string Again { get; init; }

    public static Words Of(HttpContext context)
    {
        var application = context.RequestServices.GetRequiredService<Application>();
        var language = BrowserLanguage.Of(context.Request, [_vietnamese.Language, _english.Language], application.Languages[0]);
        return language == _vietnamese.Language ? _vietnamese : _english;
    }
}
