using SealForge.Application.Dtos;
using SealForge.Domain.Enums;

namespace SealForge.Application.Services;

/// <summary>
/// Policy gate for download access. Only allows download when status is ReadyForDownload.
/// </summary>
public class DownloadGate
{
    public DownloadResult CanDownload(SigningJobStatus status)
    {
        if (status == SigningJobStatus.ReadyForDownload)
            return new DownloadResult(true, null);

        return new DownloadResult(false, $"Download not available. Job status is {status}.");
    }
}
