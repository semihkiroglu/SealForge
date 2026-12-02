namespace SealForge.Web.Ui;

/// <summary>
/// Best-effort attributes for secret fields that must not be offered to browser
/// password managers. Password managers may ignore autocomplete, so the common
/// vendor opt-out attributes are applied together. Pasting remains available.
/// </summary>
public static class PasswordManagerAttributes
{
    public static Dictionary<string, object> Create() => new()
    {
        ["autocomplete"] = "off",
        ["autocapitalize"] = "off",
        ["autocorrect"] = "off",
        ["spellcheck"] = "false",
        ["data-lpignore"] = "true",
        ["data-1p-ignore"] = "true",
        ["data-bwignore"] = "true",
        ["data-protonpass-ignore"] = "true",
        ["data-dashlane-ignore"] = "true",
        ["data-form-type"] = "other"
    };
}
