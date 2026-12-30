using System.Diagnostics;

namespace MihomoBridge.Uci;

public sealed class UciProvider
{
    private readonly string? _overrideDir;

    public UciProvider(string? overrideDir = null)
    {
        _overrideDir = overrideDir ?? Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_UCI_DIR");
    }

    public UciDocument Read(string package)
    {
        if (!string.IsNullOrEmpty(_overrideDir))
        {
            var file = Path.Combine(_overrideDir, package + ".uci");
            if (!File.Exists(file))
                throw new InvalidOperationException($"UCI override file not found: {file}");
            return UciDocument.ParseText(File.ReadAllText(file), package);
        }

        var psi = new ProcessStartInfo("uci")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-q");
        psi.ArgumentList.Add("show");
        psi.ArgumentList.Add(package);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start /sbin/uci");
        var output = proc.StandardOutput.ReadToEnd();
        var error = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"uci show {package} failed ({proc.ExitCode}): {error.Trim()}");

        return UciDocument.ParseText(output);
    }
}
