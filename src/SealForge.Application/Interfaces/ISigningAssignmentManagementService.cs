namespace SealForge.Application.Interfaces;

public sealed record SigningAssignmentChange(
    string Name,
    Guid? UserId,
    Guid? ApiClientId,
    string? CertificateThumbprint,
    bool Enabled);

public sealed record SigningAssignmentManagementResult(
    bool Succeeded,
    bool Changed,
    Guid? AssignmentId,
    string? Error)
{
    public static SigningAssignmentManagementResult Success(Guid assignmentId, bool changed) =>
        new(true, changed, assignmentId, null);

    public static SigningAssignmentManagementResult Failure(string error) =>
        new(false, false, null, error);
}

public interface ISigningAssignmentManagementService
{
    Task<SigningAssignmentManagementResult> CreateAsync(
        SigningAssignmentChange change,
        CancellationToken cancellationToken = default);

    Task<SigningAssignmentManagementResult> UpdateAsync(
        Guid assignmentId,
        SigningAssignmentChange change,
        CancellationToken cancellationToken = default);
}
