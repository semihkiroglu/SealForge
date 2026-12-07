namespace SealForge.Application.Dtos;

/// <summary>
/// Migration preview request: exact token identity plus a browser-encrypted
/// PIN. The worker decrypts it transiently and never writes the active blob.
/// </summary>
public sealed record TokenEnrollmentInventoryPreviewRequest(
    TokenSlotInfo Selected,
    EncryptedPinBlob EncryptedPin);
