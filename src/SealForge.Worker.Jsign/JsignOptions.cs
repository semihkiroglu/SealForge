namespace SealForge.Worker.Jsign;

/// <summary>
/// Configuration for Jsign invocation.
/// 
/// Security rules:
/// - NEVER store a raw PIN value in this object.
/// - Store only a file path reference to the PIN secret file.
/// - The deployer mounts the PIN file as a strict-permission read-only file.
/// 
/// Jsign command pattern (signing):
///   jsign --keystore {Pkcs11ModulePath} --storetype PKCS11
///         --alias {CertificateThumbprint} --tsaurl {TimestampUrl}
///         --storepass file:{PinSecretFilePath} {targetFile}
/// 
/// Jsign command pattern (verification):
///   jsign --verify {targetFile}
/// </summary>
public class JsignOptions
{
    /// <summary>
    /// Path to the Jsign executable (e.g. /usr/local/bin/jsign).
    /// May be null when Jsign is not installed; signing/verification
    /// will return failure/unavailable results.
    /// </summary>
    public string? ExecutablePath { get; set; }

    /// <summary>
    /// Path to the PKCS#11 module (.so or .dll) provided by deployer.
    /// Example: /usr/lib/pkcs11/libeToken.so
    /// </summary>
    public string? Pkcs11ModulePath { get; set; }

    /// <summary>
    /// Certificate thumbprint (or alias) used for key selection.
    /// Explicit thumbprint selection is required for V1.
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>
    /// Path to the PIN secret file. The file MUST be owner-only readable.
    /// This is a reference path, NEVER the actual PIN value.
    /// Example: /run/secrets/token_pin
    /// The Jsign --storepass argument uses file:{PinSecretFilePath} syntax,
    /// which instructs Jsign to read the PIN from the file, avoiding
    /// raw PIN exposure on the command line.
    /// </summary>
    public string? PinSecretFilePath { get; set; }

    /// <summary>
    /// Timestamp authority URL for Authenticode/AD-ES timestamping.
    /// Timestamping is mandatory in V1 — no skip flag.
    /// </summary>
    public string? TimestampUrl { get; set; }
}
