using SealForge.Application.Interfaces;
using SealForge.Worker.Jsign;

namespace SealForge.Pkcs11Probe;

public sealed class Pkcs11ProbeMarker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 3)
            return 2;

        var provider = new Pkcs11KeyAccessProvider(new JsignOptions
        {
            Pkcs11ModulePath = args[0],
            PinSecretFilePath = args[1]
        });

        var result = await provider.SelectKeyAsync(
            new KeySelector.ThumbprintSelector(args[2]),
            CancellationToken.None);

        if (!result.Success || !string.Equals(result.KeyId, args[2], StringComparison.Ordinal))
        {
            Console.Error.WriteLine(result.Message ?? "PKCS#11 session probe failed.");
            return 1;
        }

        return 0;
    }
}
