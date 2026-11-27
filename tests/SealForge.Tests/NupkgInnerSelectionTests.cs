using SealForge.Domain.Entities;
using SealForge.Domain.Enums;

namespace SealForge.Tests;

/// <summary>
/// P1: a job records which artifact types inside a .nupkg must be signed.
/// Zero means package-only (the existing behavior).
/// </summary>
public class NupkgInnerSelectionTests
{
    private static SigningJob NupkgJob() =>
        new("nupkg-job", "package.nupkg", ArtifactType.Nupkg);

    [Fact]
    public void Default_IsPackageOnly()
    {
        var job = NupkgJob();

        Assert.Equal(0, (int)job.NupkgInnerArtifactTypes);
    }

    [Fact]
    public void Select_ExeAndDll_IsPreserved()
    {
        var job = NupkgJob();

        job.SelectNupkgInnerArtifacts(ArtifactType.Exe | ArtifactType.Dll);

        Assert.Equal(ArtifactType.Exe | ArtifactType.Dll, job.NupkgInnerArtifactTypes);
    }

    [Fact]
    public void Select_OnNonNupkgJob_IsRejected()
    {
        var job = new SigningJob("exe-job", "tool.exe", ArtifactType.Exe);

        Assert.Throws<InvalidOperationException>(
            () => job.SelectNupkgInnerArtifacts(ArtifactType.Exe));
    }

    [Fact]
    public void Select_RejectsTypesOutsideExeAndDll()
    {
        var job = NupkgJob();

        Assert.Throws<ArgumentException>(
            () => job.SelectNupkgInnerArtifacts(ArtifactType.Exe | ArtifactType.Msi));
        Assert.Throws<ArgumentException>(
            () => job.SelectNupkgInnerArtifacts(ArtifactType.Nupkg));
    }

    [Fact]
    public void Select_IsImmutableAfterEnqueue()
    {
        var job = NupkgJob();
        job.Enqueue();

        Assert.Throws<InvalidOperationException>(
            () => job.SelectNupkgInnerArtifacts(ArtifactType.Exe));
    }
}
