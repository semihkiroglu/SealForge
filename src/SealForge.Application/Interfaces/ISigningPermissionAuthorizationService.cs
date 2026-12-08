using SealForge.Application.Dtos;
using SealForge.Domain.Entities;

namespace SealForge.Application.Interfaces;

public sealed record SigningPermissionDecision(SigningAssignment? Assignment, TokenCertificate? Certificate, string? Error = null)
{
    public bool IsAuthorized => Assignment is not null && Certificate is not null && Error is null;
    public SigningTarget? Target => IsAuthorized ? ToTarget(Certificate!) : null;
    public bool MatchesJob(SigningJob job) =>
        IsAuthorized && Assignment!.Id == job.SigningAssignmentId &&
        Assignment.Revision == job.PermissionRevision &&
        (Assignment.RequiresAdminApproval == job.RequiresAdminApproval ||
         (job.NupkgInnerLimitOverride && job.RequiresAdminApproval)) &&
        Certificate!.Id == job.TokenCertificateId &&
        Certificate.RegisteredTokenId == job.RegisteredTokenId &&
        Certificate.Fingerprint == job.CertificateFingerprint &&
        Certificate.Thumbprint == job.CertificateThumbprint;

    public static SigningPermissionDecision Denied() => new(null, null, "The signing permission is unavailable or unauthorized.");
    public static SigningTarget ToTarget(TokenCertificate certificate)
    {
        var token = certificate.RegisteredToken;
        return new(token.Id, certificate.Id, token.ModulePath, token.SlotId, token.Serial, token.Manufacturer,
            certificate.Thumbprint, certificate.Fingerprint, certificate.Label, certificate.KeyId,
            token.TimestampUrl);
    }
}

public interface ISigningPermissionAuthorizationService
{
    Task<SigningPermissionDecision> AuthorizeAsync(Guid assignmentId, Guid? userId, Guid? apiClientId,
        CancellationToken cancellationToken = default);
    Task<SigningPermissionDecision> AuthorizeJobAsync(SigningJob job, CancellationToken cancellationToken = default);
}

public interface ICertificateKeyVerifier
{
    Task<KeyAccessResult> VerifyAsync(SigningTarget target, CancellationToken cancellationToken = default);
}

/// <summary>
/// Verifies a target with a caller-supplied encrypted PIN. Used by migration
/// before the target token or certificate exists in PostgreSQL.
/// </summary>
public interface ICertificateKeyVerifierWithPin
{
    Task<KeyAccessResult> VerifyWithPinAsync(
        SigningTarget target,
        EncryptedPinBlob encryptedPin,
        CancellationToken cancellationToken = default);
}
