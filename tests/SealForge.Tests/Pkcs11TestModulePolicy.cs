using SealForge.Worker.Jsign;

namespace SealForge.Tests;

internal static class Pkcs11TestModulePolicy
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize()
    {
        Pkcs11ModuleCatalog.AddTrustedRootForTests(Path.GetTempPath());
        Pkcs11ModuleCatalog.AddTrustedRootForTests("/usr/lib/softhsm");
    }
}
