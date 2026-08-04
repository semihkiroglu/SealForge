using System.Diagnostics;
using System.Text;
using SealForge.Domain.Enums;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Builds Jsign command-line arguments for signing.
/// 
/// Security guarantees:
/// - Commands NEVER contain a raw PIN value.
/// - The PIN is referenced via Jsign's file: syntax for --storepass.
/// - PKCS#11 module paths are wrapped in a SunPKCS11 configuration.
/// - Certificate thumbprints are resolved to PKCS#11 certificate labels before
///   they are passed to Jsign as --alias.
/// 
/// Supported artifact types: .exe, .dll, .msi, .nupkg.
/// </summary>
public class JsignCommandBuilder
{
    /// <summary>
    /// Build the ProcessStartInfo for a Jsign signing command.
    /// </summary>
    public virtual ProcessStartInfo BuildSignProcess(string filePath, ArtifactType artifactType, JsignOptions options)
    {
        var args = BuildSignArgs(filePath, artifactType, options);
        return new ProcessStartInfo
        {
            FileName = options.ExecutablePath ?? "jsign",
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    /// <summary>
    /// Build the argument string for a Jsign signing command.
    /// 
    /// Jsign 7.x PKCS#11 command pattern:
    ///   jsign --keystore /tmp/sealforge-pkcs11-{id}.cfg
    ///         --storetype PKCS11 --alias {certificateLabel}
    ///         --tsaurl {tsaUrl} --storepass file:{pinFilePath} {targetFile}
    ///
    /// JsignSigningTool supplies a short-lived configuration-file path. For
    /// callers that use this builder directly, the documented inline
    /// SunPKCS11 form is retained when Pkcs11ConfigPath is not set.
    ///
    /// The --storepass argument uses Jsign's file: prefix to read the PIN
    /// from a file, preventing raw PIN exposure in process arguments,
    /// logs, or audit.
    /// </summary>
    public string BuildSignArgs(string filePath, ArtifactType artifactType, JsignOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var sb = new StringBuilder();

        // Executable path is the first token (used as FileName in ProcessStartInfo)
        // Append arguments only.
        AppendKeystoreArg(sb, options);
        AppendStoreTypeArg(sb);
        AppendAliasArg(sb, options);
        AppendTimestampUrlArg(sb, options);
        AppendStorePassArg(sb, options);
        AppendTargetFileArg(sb, filePath);

        return sb.ToString().Trim();
    }

    private static void AppendKeystoreArg(StringBuilder sb, JsignOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Pkcs11ConfigPath))
        {
            AppendQuotedOption(sb, "--keystore", options.Pkcs11ConfigPath.Trim());
            return;
        }

        var inlineConfiguration = Pkcs11JsignConfigurationResolver.BuildInlineConfiguration(options);
        sb.Append("--keystore=");
        AppendQuotedValue(sb, inlineConfiguration);
        sb.Append(' ');
    }

    private static void AppendStoreTypeArg(StringBuilder sb)
    {
        sb.Append("--storetype PKCS11 ");
    }

    private static void AppendAliasArg(StringBuilder sb, JsignOptions options)
    {
        var certificateLabel = Pkcs11JsignConfigurationResolver.ResolveCertificateLabel(options);
        if (!string.IsNullOrEmpty(certificateLabel))
            AppendQuotedOption(sb, "--alias", certificateLabel);
    }

    private static void AppendTimestampUrlArg(StringBuilder sb, JsignOptions options)
    {
        if (!string.IsNullOrEmpty(options.TimestampUrl))
            AppendQuotedOption(sb, "--tsaurl", options.TimestampUrl);
    }

    /// <summary>
    /// Append --storepass argument using file: syntax to reference the PIN file.
    /// NEVER passes the raw PIN value on the command line.
    /// Verification is performed by a separate supported verifier and never
    /// invokes Jsign with a PIN reference.
    /// </summary>
    private static void AppendStorePassArg(StringBuilder sb, JsignOptions options)
    {
        if (!string.IsNullOrEmpty(options.PinSecretFilePath))
        {
            // Jsign supports --storepass file:/path/to/lease to read the PIN from
            // the short-lived worker lease. This avoids exposing raw PIN data in
            // process arguments, logs, or audit records.
            AppendQuotedOption(sb, "--storepass", $"file:{options.PinSecretFilePath}");
        }
    }

    private static void AppendTargetFileArg(StringBuilder sb, string filePath)
    {
        AppendQuotedValue(sb, filePath);
    }

    private static void AppendQuotedOption(StringBuilder sb, string option, string value)
    {
        sb.Append(option).Append(' ');
        AppendQuotedValue(sb, value);
        sb.Append(' ');
    }

    private static void AppendQuotedValue(StringBuilder sb, string value)
    {
        sb.Append('"');
        sb.Append(value.Replace("\"", "\\\"", StringComparison.Ordinal));
        sb.Append('"');
    }
}
