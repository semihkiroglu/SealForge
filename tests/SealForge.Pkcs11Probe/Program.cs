using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Worker.Jsign;

namespace SealForge.Pkcs11Probe;

public sealed class Pkcs11ProbeMarker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 4 && string.Equals(args[0], "--status", StringComparison.Ordinal))
            return await RunStatusProbeAsync(args[1], args[2], args[3]);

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

    private static async Task<int> RunStatusProbeAsync(
        string modulePath,
        string pinSecretFilePath,
        string certificateThumbprint)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("TimestampProbe");
        using var serviceProvider = services.BuildServiceProvider();

        var probe = new HardwareTokenStatusProbe(
            new JsignOptions
            {
                Pkcs11ModulePath = modulePath,
                PinSecretFilePath = string.IsNullOrWhiteSpace(pinSecretFilePath)
                    ? null
                    : pinSecretFilePath,
                CertificateThumbprint = string.IsNullOrWhiteSpace(certificateThumbprint)
                    ? null
                    : certificateThumbprint
            },
            new AuthenticodeVerificationOptions(),
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<IServiceScopeFactory>());

        var status = await probe.GetStatusAsync();
        Console.WriteLine(JsonSerializer.Serialize(
            status,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return 0;
    }
}
