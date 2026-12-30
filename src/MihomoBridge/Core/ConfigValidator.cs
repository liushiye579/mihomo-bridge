using System.Diagnostics;

namespace MihomoBridge.Core;

public sealed record ValidationResult(bool Ok, bool Executed, string Message);

public sealed class ConfigValidator
{
    public ValidationResult Validate(string validatorCmd, string file, string? workingDir = null)
    {
        if (string.IsNullOrWhiteSpace(validatorCmd) || !File.Exists(validatorCmd))
            return new ValidationResult(true, false, "validator unavailable, skipped");

        var psi = new ProcessStartInfo(validatorCmd)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir))
        {
            psi.WorkingDirectory = workingDir;
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(workingDir);
            var openClashShare = "/usr/share/openclash";
            if (Directory.Exists(openClashShare))
            {
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(openClashShare);
            }
        }
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(file);

        using var proc = Process.Start(psi);
        if (proc is null)
            return new ValidationResult(true, false, "validator start failed, skipped");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);

        var message = (stdout + " " + stderr).Trim();
        if (proc.ExitCode == 0)
            return new ValidationResult(true, true, message.Length > 0 ? message : "ok");
        return new ValidationResult(false, true, $"exit={proc.ExitCode}: {message}");
    }
}
