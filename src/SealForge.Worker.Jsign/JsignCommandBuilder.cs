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
    /// Jsign command pattern:
    ///   jsign --keystore {pkcs11Module} --storetype PKCS11
    ///         --alias {thumbprint} --tsaurl {tsaUrl}
    ///         --storepass file:{pinFilePath} {targetFile}
    /// 
    /// The --storepass argument uses Jsign's file: prefix to read the PIN
    /// from a file, preventing raw PIN exposure in process arguments,
    /// logs, or audit.
    /// </summary>
    public string BuildSignArgs(string filePath, ArtifactType artifactType, JsignOptions options)
    {
        var sb = new StringBuilder();

        // Executable path is the first token (used as FileName in ProcessStartInfo)
        // Append arguments only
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
        if (!string.IsNullOrEmpty(options.Pkcs11ModulePath))
        {
            sb.Append("--keystore \"");
            sb.Append(options.Pkcs11ModulePath);
            sb.Append("\" ");
        }
    }

    private static void AppendStoreTypeArg(StringBuilder sb)
    {
        sb.Append("--storetype PKCS11 ");
    }

    private static void AppendAliasArg(StringBuilder sb, JsignOptions options)
    {
        if (!string.IsNullOrEmpty(options.CertificateThumbprint))
        {
            sb.Append("--alias \"");
            sb.Append(options.CertificateThumbprint);
            sb.Append("\" ");
        }
    }

    private static void AppendTimestampUrlArg(StringBuilder sb, JsignOptions options)
    {
        if (!string.IsNullOrEmpty(options.TimestampUrl))
        {
            sb.Append("--tsaurl \"");
            sb.Append(options.TimestampUrl);
            sb.Append("\" ");
        }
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
            // Jsign supports --storepass file:/path/to/pin to read PIN from file.
            // This avoids exposing the raw PIN in process arguments, logs, or audit.
            sb.Append("--storepass \"file:");
            sb.Append(options.PinSecretFilePath);
            sb.Append("\" ");
        }
    }

    private static void AppendTargetFileArg(StringBuilder sb, string filePath)
    {
        sb.Append("\"");
        sb.Append(filePath);
        sb.Append("\"");
    }
}
