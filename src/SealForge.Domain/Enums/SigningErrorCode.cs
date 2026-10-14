namespace SealForge.Domain.Enums;

/// <summary>
/// Stable, machine-readable failure classifications for signing and verification.
/// The member names intentionally use upper snake case because they are part of
/// the external failure contract.
/// </summary>
public enum SigningErrorCode
{
    INPUT_ARTIFACT_NOT_FOUND,
    UNSUPPORTED_ARTIFACT_TYPE,
    TRUST_BUNDLE_UNAVAILABLE,
    TOOL_UNAVAILABLE,
    TRUST_ANCHOR_NOT_FOUND,
    CHAIN_BROKEN,
    TIMESTAMP_UNTRUSTED,
    PACKAGE_SIGNATURE_INVALID,
    VERIFICATION_INDETERMINATE,
    TOOL_EXECUTION_FAILED,
    OPERATION_CANCELLED,
    SIGNING_CONFIGURATION_INVALID,
    SIGNING_CREDENTIAL_UNAVAILABLE,
    SIGNING_COMMAND_FAILED,
    SIGNING_TARGET_MISMATCH
}