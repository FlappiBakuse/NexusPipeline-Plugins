using NexusPipeline.Extensibility.Lifecycle;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class SdkCheckInPageActions
{
    private const string Dialog = "[role=\"dialog\"]";
    private const string MiAvatar = "a.header__avatar";
    private const string KuroAvatar = ".right-section button.personal-center-btn";
    private const string SklandEntry = ".header-right .header-button";
    private const string SkportAvatar = "header .header-right [class*=\"Header__AvatarWrapper\"]";
    private const string SkportMenu = ".tooltip-modal [class*=\"HAvatar__PopoverWrapper\"] [class*=\"HAvatar__ItemBlock\"]";

    internal static LoginPageActions For(string platform) => platform switch
    {
        "cn" => new([
            Match("#mihoyo-login-platform-iframe, iframe[src*=\"user.miyoushe.com\"], iframe[src*=\"user.mihoyo.com\"], .mhy-login-dialog, " + Dialog),
            Match(MiAvatar, "account-link")
        ], [Click(MiAvatar)]),
        "kuro" => new([Match(Dialog + ", iframe[src*=\"login\"]"), Match(KuroAvatar, "other-text")], [Click(KuroAvatar)]),
        "skland" => new([
            Match("iframe[src*=\"hypergryph.com\"], " + Dialog + ", .hg-sdk-base-vars"),
            Match(SklandEntry, "other-text"),
            Match(".header-right:not(:has(.header-button)) [class*=\"Avatar\"]")
        ], [Click(SklandEntry, "login-text")]),
        "skport" => new([
            Match("iframe[src*=\"gryphline.com\"], " + Dialog),
            Match(".hg-sdk-base-vars", "absolute"),
            Match(SkportAvatar + ":has(img[src]:not([src=\"\"]))"),
            new(SkportMenu, "label", ["logout", "log out", "sign out", "退出登录", "退出登錄", "退出", "登出", "注销", "註銷", "ログアウト", "로그아웃"])
        ], [
            new(new(SkportMenu, "label", ["login", "log in", "sign in", "登录", "登錄", "登入", "ログイン", "로그인"]), true, SkportAvatar, ""),
            new(Match(SkportAvatar), false, "", SkportMenu)
        ]),
        "os" => new([], []),
        _ => throw new CheckInFailure("credential_capture_policy_invalid")
    };

    private static LoginPageClick Click(string selector, string kind = "visible") => new(Match(selector, kind), false, "", "");
    private static LoginPageMatch Match(string selector, string kind = "visible") => new(selector, kind, []);
}
