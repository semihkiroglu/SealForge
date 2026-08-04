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
///   jsign --keystore /run/secrets/sealforge-pkcs11.cfg
///         --storetype PKCS11 --alias {CertificateLabel}
///         --tsaurl {TimestampUrl} --storepass file:{PinSecretFilePath} {targetFile}
///
/// The worker materializes the SunPKCS11 configuration for each invocation
/// unless Pkcs11ConfigPath is explicitly provided. The generated file contains
/// no PIN or private-key material and is deleted after Jsign exits.
///
/// </summary>
public class JsignOptions
{
    /// <summary>
    /// Path to the Jsign executable bundled in the worker image
    /// (/usr/local/bin/jsign, pinned in deploy/docker/worker/Dockerfile).
    /// Set by the worker at startup; it is not a configuration source.
    /// May be null when Jsign is not installed; signing returns a
    /// failure/unavailable result.
    /// </summary>
    public string? ExecutablePath { get; set; }

    /// <summary>
    /// Path to the PKCS#11 module (.so or .dll) provided by deployer.
    /// Example: /usr/lib/pkcs11/your-module.so
    /// The Jsign command builder wraps this path in a SunPKCS11 configuration;
    /// the raw module path is never passed as the PKCS11 keystore.
    /// </summary>
    public string? Pkcs11ModulePath { get; set; }

    /// <summary>
    /// Optional comma-, semicolon-, or newline-separated PKCS#11 modules
    /// scanned in addition to the default OpenSC module.
    /// </summary>
    public string? Pkcs11ExtraLibs { get; set; }

    /// <summary>
    /// Optional PKCS#11 slot ID. When omitted, the first token-present slot
    /// reported by the module is used when the SunPKCS11 configuration
    /// is built. Values may be decimal or hexadecimal (for example, 0x0).
    /// </summary>
    public string? Pkcs11Slot { get; set; }

    /// <summary>
    /// Optional path to a deployer-provided SunPKCS11 configuration file.
    /// When set, it is passed directly as Jsign's --keystore value and must
    /// contain the module library and slot settings. When omitted, the worker
    /// creates a short-lived configuration file from Pkcs11ModulePath and
    /// Pkcs11Slot for each sign invocation.
    /// </summary>
    public string? Pkcs11ConfigPath { get; set; }

    /// <summary>
    /// Optional PKCS#11 certificate label (CKA_LABEL) used as Jsign's alias.
    /// Set this when the token does not expose readable certificate values.
    /// When omitted, the label is resolved by matching CertificateThumbprint
    /// against the certificate bytes on the token.
    /// </summary>
    public string? CertificateLabel { get; set; }

    /// <summary>
    /// Certificate SHA-1 thumbprint used to identify the signing certificate
    /// on the token. This is not passed to Jsign as --alias: Jsign receives the
    /// certificate's PKCS#11 label instead.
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

    /// <summary>
    /// Creates an equivalent options instance with an alternate PKCS#11
    /// configuration-file path for the duration of one Jsign invocation.
    /// </summary>
    internal JsignOptions WithPkcs11ConfigPath(string configPath)
        => new()
        {
            ExecutablePath = ExecutablePath,
            Pkcs11ModulePath = Pkcs11ModulePath,
            Pkcs11ExtraLibs = Pkcs11ExtraLibs,
            Pkcs11Slot = Pkcs11Slot,
            Pkcs11ConfigPath = configPath,
            CertificateLabel = CertificateLabel,
            CertificateThumbprint = CertificateThumbprint,
            PinSecretFilePath = PinSecretFilePath,
            TimestampUrl = TimestampUrl
        };
}
