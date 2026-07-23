namespace SealForge.Tests;

/// <summary>
/// Deployment-boundary tests for the signing worker. Each test first verifies the
/// committed compose file and then mutates a copy with an attack configuration to
/// prove that the corresponding guard is not vacuous.
/// </summary>
public class WorkerBoundaryIsolationTests
{
    private const string WorkerService = "sealforge-worker-jsign";
    private const string WebService = "sealforge-web";

    [Fact]
    public void ProcessMemoryAttack_WorkerCannotSharePidNamespaceOrPtracePeers()
    {
        var compose = ReadCompose();

        Assert.DoesNotContain(Validate(compose), p => p.StartsWith("PROCESS:", StringComparison.Ordinal));

        var attacked = InsertDirective(compose, WorkerService, "pid: host");
        Assert.Contains(Validate(attacked), p => p.StartsWith("PROCESS:", StringComparison.Ordinal));
    }

    [Fact]
    public void FilesystemAttack_WorkerCannotMountHostRootOrWebOnlySecrets()
    {
        var compose = ReadCompose();

        Assert.DoesNotContain(Validate(compose), p => p.StartsWith("FILESYSTEM:", StringComparison.Ordinal));

        var hostRootAttack = InsertWorkerVolume(compose, "/:/host:rw");
        Assert.Contains(Validate(hostRootAttack), p => p.StartsWith("FILESYSTEM:", StringComparison.Ordinal));

        var webSecretAttack = InsertWorkerVolume(compose,
            "./secrets/sealforge_protector_key:/run/secrets/sealforge_protector_key:ro");
        Assert.Contains(Validate(webSecretAttack), p => p.StartsWith("FILESYSTEM:", StringComparison.Ordinal));
    }

    [Fact]
    public void IpcAttack_WorkerCannotJoinHostIpcNamespaceOrPublishControlPort()
    {
        var compose = ReadCompose();

        Assert.DoesNotContain(Validate(compose), p => p.StartsWith("IPC:", StringComparison.Ordinal));

        var hostIpcAttack = InsertDirective(compose, WorkerService, "ipc: host");
        Assert.Contains(Validate(hostIpcAttack), p => p.StartsWith("IPC:", StringComparison.Ordinal));

        var publishedPortAttack = InsertDirective(compose, WorkerService, "ports: [\"9000:9000\"]");
        Assert.Contains(Validate(publishedPortAttack), p => p.StartsWith("IPC:", StringComparison.Ordinal));
    }

    [Fact]
    public void CrossServiceSecretAttack_WebCannotMountWorkerPinOrPkcs11Material()
    {
        var compose = ReadCompose();

        Assert.DoesNotContain(Validate(compose), p => p.StartsWith("CROSS-SERVICE:", StringComparison.Ordinal));

        var attacked = InsertDirective(compose, WebService,
            "volumes: [\"./secrets/token_pin:/run/secrets/token_pin:ro\"]");
        Assert.Contains(Validate(attacked), p => p.StartsWith("CROSS-SERVICE:", StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> Validate(string compose)
    {
        var problems = new List<string>();
        var worker = ActiveServiceLines(compose, WorkerService);
        var web = ActiveServiceLines(compose, WebService);
        var workerText = string.Join('\n', worker);
        var webText = string.Join('\n', web);

        if (worker.Count == 0)
            problems.Add("PROCESS: worker service is missing");

        if (HasKey(worker, "pid") ||
            HasValue(worker, "privileged", "true") ||
            workerText.Contains("SYS_PTRACE", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("PROCESS: worker may inspect another process namespace");
        }

        if (worker.Any(IsDangerousHostMount) ||
            workerText.Contains("sealforge_protector_key", StringComparison.OrdinalIgnoreCase) ||
            workerText.Contains("dataprotection", StringComparison.OrdinalIgnoreCase) ||
            workerText.Contains("./certs", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("FILESYSTEM: worker can reach host control paths or web-only secrets");
        }

        RequireReadOnlyMount(worker, "/run/secrets/token_pin", problems);
        RequireReadOnlyMount(worker, "/usr/lib/pkcs11", problems);
        RequireReadOnlyMount(worker, "/etc/ssl/certs/sealforge", problems);

        if (HasKey(worker, "ipc") ||
            HasValue(worker, "network_mode", "host") ||
            HasKey(worker, "ports") ||
            HasKey(worker, "expose"))
        {
            problems.Add("IPC: worker may join host IPC/network or expose a listener");
        }

        if (webText.Contains("/run/secrets/token_pin", StringComparison.OrdinalIgnoreCase) ||
            webText.Contains("/usr/lib/pkcs11", StringComparison.OrdinalIgnoreCase) ||
            webText.Contains("Worker__PinSecretFilePath", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("CROSS-SERVICE: web can access worker-only signing material");
        }

        return problems;
    }

    private static void RequireReadOnlyMount(
        IReadOnlyList<string> lines,
        string target,
        ICollection<string> problems)
    {
        var mount = lines.FirstOrDefault(l =>
            l.TrimStart().StartsWith("- ", StringComparison.Ordinal) &&
            l.Contains($":{target}", StringComparison.OrdinalIgnoreCase));
        if (mount is null || !mount.TrimEnd().EndsWith(":ro", StringComparison.OrdinalIgnoreCase))
            problems.Add($"FILESYSTEM: required mount {target} is absent or writable");
    }

    private static bool IsDangerousHostMount(string line)
    {
        var compact = line.Replace(" ", string.Empty, StringComparison.Ordinal);
        return compact.StartsWith("-/:", StringComparison.Ordinal) ||
               compact.Contains("/var/run/docker.sock", StringComparison.OrdinalIgnoreCase) ||
               compact.Contains("/run/containerd/containerd.sock", StringComparison.OrdinalIgnoreCase) ||
               compact.Contains("/proc:/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasKey(IEnumerable<string> lines, string key) =>
        lines.Any(l => l.TrimStart().StartsWith($"{key}:", StringComparison.OrdinalIgnoreCase));

    private static bool HasValue(IEnumerable<string> lines, string key, string value) =>
        lines.Any(l => string.Equals(l.Trim(), $"{key}: {value}", StringComparison.OrdinalIgnoreCase));

    private static List<string> ActiveServiceLines(string compose, string serviceName) =>
        ServiceLines(compose, serviceName)
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
            .ToList();

    private static List<string> ServiceLines(string compose, string serviceName)
    {
        var lines = Normalize(compose).Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == $"{serviceName}:");
        Assert.True(start >= 0, $"Compose service not found: {serviceName}");

        var serviceIndent = Indent(lines[start]);
        var end = lines.Length;
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;
            if (Indent(lines[i]) <= serviceIndent)
            {
                end = i;
                break;
            }
        }

        return lines.Skip(start + 1).Take(end - start - 1).ToList();
    }

    private static string InsertDirective(string compose, string serviceName, string directive)
    {
        var lines = Normalize(compose).Split('\n').ToList();
        var start = lines.FindIndex(l => l.Trim() == $"{serviceName}:");
        Assert.True(start >= 0, $"Compose service not found: {serviceName}");
        lines.Insert(start + 1, new string(' ', Indent(lines[start]) + 2) + directive);
        return string.Join('\n', lines);
    }

    private static string InsertWorkerVolume(string compose, string mount)
    {
        var lines = Normalize(compose).Split('\n').ToList();
        var start = lines.FindIndex(l => l.Trim() == $"{WorkerService}:");
        Assert.True(start >= 0, $"Compose service not found: {WorkerService}");
        var serviceIndent = Indent(lines[start]);
        var volumes = lines.FindIndex(start + 1, l =>
            Indent(l) == serviceIndent + 2 && l.Trim() == "volumes:");
        Assert.True(volumes > start, "Worker volumes section not found");
        lines.Insert(volumes + 1, new string(' ', serviceIndent + 4) + "- " + mount);
        return string.Join('\n', lines);
    }

    private static string ReadCompose() =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Worker.Jsign")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("SealForge repository root could not be located.");
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    private static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal);
}
