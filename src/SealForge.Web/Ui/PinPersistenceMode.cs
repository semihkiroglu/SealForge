namespace SealForge.Web.Ui;

/// <summary>
/// Controls how long the worker keeps the provisioned token PIN.
/// The database stores this as two policy booleans; a registration can never
/// be both single-use and restart-persistent.
/// </summary>
public enum PinPersistenceMode
{
    WorkerSession,
    OneJob,
    AcrossRestarts
}

public static class PinPersistenceModeText
{
    public static string Label(PinPersistenceMode mode) => mode switch
    {
        PinPersistenceMode.OneJob => "One signing job",
        PinPersistenceMode.AcrossRestarts => "Across worker restarts",
        _ => "This worker session"
    };

    public static string Description(PinPersistenceMode mode) => mode switch
    {
        PinPersistenceMode.OneJob =>
            "Use the PIN for the next signing job, then zeroize it automatically.",
        PinPersistenceMode.AcrossRestarts =>
            "Keep the encrypted PIN and RSA key in the owner-only secret volume across restarts.",
        _ =>
            "Keep the PIN in worker memory until the worker restarts."
    };

    public static PinPersistenceMode FromPolicy(bool pinPersist, bool pinSingleUse) =>
        pinPersist
            ? PinPersistenceMode.AcrossRestarts
            : pinSingleUse
                ? PinPersistenceMode.OneJob
                : PinPersistenceMode.WorkerSession;
}
