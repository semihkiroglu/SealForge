using SealForge.Application.Interfaces;

namespace SealForge.Web.Ui;

/// <summary>
/// One entry in the rate-limit "Limit kind" filter. A null kind is the
/// "All kinds" option, so clearing the filter and choosing that option agree.
/// </summary>
public sealed record LimitKindOption(RateLimitKind? Kind, string Label)
{
    public static LimitKindOption All { get; } = new(null, "All kinds");

    public static IReadOnlyList<LimitKindOption> Options { get; } =
    [
        All,
        new(RateLimitKind.LoginIp, "Login · IP"),
        new(RateLimitKind.LoginUsername, "Login · username"),
        new(RateLimitKind.PasswordResetConsume, "Reset-code use"),
        new(RateLimitKind.PasswordResetGenerate, "Reset-code creation"),
    ];

    public static string LabelFor(RateLimitKind kind) =>
        Options.FirstOrDefault(option => option.Kind == kind)?.Label ?? kind.ToString();
}
