namespace MihomoBridge.Core;

public sealed record TargetResolution(
    string PrimaryPath,
    string? SecondaryPath,
    int? KernelPid,
    string? Warning)
{
    public IReadOnlyList<string> AllWritePaths =>
        SecondaryPath is null ? new[] { PrimaryPath } : new[] { PrimaryPath, SecondaryPath };
}

public sealed class TargetPathResolver
{
    private readonly string _procDir;

    public TargetPathResolver(string? procDir = null)
    {
        _procDir = procDir ?? Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_PROC_DIR") ?? "/proc";
    }

    public TargetResolution Resolve(string configPath, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            throw new InvalidOperationException("UCI openclash.config.config_path is empty");

        var fileName = Path.GetFileName(configPath.Trim());
        if (string.IsNullOrWhiteSpace(fileName) ||
            (!fileName.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) &&
             !fileName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Invalid config_path file name: {configPath}");
        }

        var derivedPath = Path.Combine(targetDir, fileName);
        var (kernelPath, kernelPid) = FindKernelConfigFile(targetDir);

        if (kernelPath is not null &&
            !string.Equals(Path.GetFullPath(kernelPath), Path.GetFullPath(derivedPath), StringComparison.Ordinal))
        {
            return new TargetResolution(
                PrimaryPath: kernelPath,
                SecondaryPath: derivedPath,
                KernelPid: kernelPid,
                Warning: $"UCI config_path derives {derivedPath} but running kernel uses {kernelPath}; both written, restart OpenClash when convenient to align");
        }

        if (kernelPath is null)
        {
            return new TargetResolution(
                PrimaryPath: derivedPath,
                SecondaryPath: null,
                KernelPid: null,
                Warning: "Running Mihomo kernel -f argument not found; using UCI-derived path only");
        }

        return new TargetResolution(derivedPath, null, kernelPid, null);
    }

    private (string? Path, int? Pid) FindKernelConfigFile(string targetDir)
    {
        if (!Directory.Exists(_procDir))
            return (null, null);

        foreach (var entry in Directory.EnumerateDirectories(_procDir))
        {
            var name = Path.GetFileName(entry);
            if (!int.TryParse(name, out var pid))
                continue;

            string[] args;
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(entry, "cmdline"));
                args = System.Text.Encoding.UTF8.GetString(bytes)
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            if (args.Length == 0)
                continue;
            var exe = Path.GetFileName(args[0]);
            if (!(exe.Contains("clash", StringComparison.OrdinalIgnoreCase) ||
                  exe.Contains("mihomo", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (string.Equals(exe, "openclash_watchdog.sh", StringComparison.OrdinalIgnoreCase))
                continue;

            var config = ExtractConfigArg(args);
            if (config is null)
                continue;

            if (!Path.IsPathRooted(config))
                config = Path.Combine(targetDir, config);
            config = Path.GetFullPath(config);

            if (!string.Equals(Path.GetDirectoryName(config), Path.GetFullPath(targetDir), StringComparison.Ordinal))
                continue;

            return (config, pid);
        }

        return (null, null);
    }

    private static string? ExtractConfigArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a is "-f" or "--config-file" && i + 1 < args.Length)
                return args[i + 1];
            if (a.StartsWith("-f=", StringComparison.Ordinal))
                return a[3..];
            if (a.StartsWith("--config-file=", StringComparison.Ordinal))
                return a["--config-file=".Length..];
        }
        return null;
    }
}
