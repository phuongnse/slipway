using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// The words of the pages on which the server says one thing. All others have theirs in web/src/words/. A page is
/// in the language of the browser when Slipway speaks it, else in the first language of the application when Slipway
/// speaks that, and else in English.
/// </summary>
internal sealed record Words
{
    private static readonly Words _english = new()
    {
        Language = "en",
        NoPage = "There is no such page.",
        NotUsable = "The application cannot be used at the moment. Whoever looks after it has to correct something.",
        WhereTo = "Where do you want to go?",
        SignInFailed = signIn => $"Signing in with “{signIn}” did not work.",
        SignInUnreachable = signIn => $"The sign-in “{signIn}” cannot be reached.",
        BelongsToNotOne = what => $"This account cannot be used, since it does not name exactly one “{what}”.",
        NotThisAccount = signIn => $"This account cannot be used for “{signIn}”.",
        SignedOutHere = signIn => $"You have signed out of Slipway. In this browser you can still be signed in to your account for “{signIn}”.",
        SignedOut = "You have signed out of Slipway. In this browser you can still be signed in to your account.",
        AnotherAccount = "Use another account",
        ToFirstPage = "Go to the first page",
        Again = "Try again",
    };

    private static readonly Words _vietnamese = new()
    {
        Language = "vi",
        NoPage = "Không có trang này.",
        NotUsable = "Ứng dụng tạm thời không dùng được. Người quản trị cần sửa lại cấu hình.",
        WhereTo = "Bạn muốn vào đâu?",
        SignInFailed = signIn => $"Đăng nhập bằng “{signIn}” không thành công.",
        SignInUnreachable = signIn => $"Không kết nối được với hệ thống đăng nhập “{signIn}”.",
        BelongsToNotOne = what => $"Không dùng được tài khoản này vì nó không cho biết đúng một “{what}”.",
        NotThisAccount = signIn => $"Không dùng được tài khoản này cho “{signIn}”.",
        SignedOutHere = signIn => $"Bạn đã đăng xuất khỏi Slipway. Trên trình duyệt này, tài khoản của bạn ở “{signIn}” có thể vẫn đang đăng nhập.",
        SignedOut = "Bạn đã đăng xuất khỏi Slipway. Trên trình duyệt này, tài khoản của bạn có thể vẫn đang đăng nhập.",
        AnotherAccount = "Dùng tài khoản khác",
        ToFirstPage = "Về trang đầu",
        Again = "Thử lại",
    };

    /// <summary>The language of the page, which is the one that Slipway has words in.</summary>
    public required string Language { get; init; }

    public required string NoPage { get; init; }

    public required string NotUsable { get; init; }

    public required string WhereTo { get; init; }

    public required Func<string, string> SignInFailed { get; init; }

    public required Func<string, string> SignInUnreachable { get; init; }

    public required Func<string, string> BelongsToNotOne { get; init; }

    public required Func<string, string> NotThisAccount { get; init; }

    public required Func<string, string> SignedOutHere { get; init; }

    public required string SignedOut { get; init; }

    public required string AnotherAccount { get; init; }

    public required string ToFirstPage { get; init; }

    public required string Again { get; init; }

    public static Words Of(HttpContext context)
    {
        var application = context.RequestServices.GetRequiredService<Application>();
        var language = BrowserLanguage.Of(context.Request, [_vietnamese.Language, _english.Language], application.Languages[0]);
        return language == _vietnamese.Language ? _vietnamese : _english;
    }
}
