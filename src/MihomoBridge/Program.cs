using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MihomoBridge.Core;
using MihomoBridge.Models;
using MihomoBridge.Uci;

internal static class Program
{
    private static volatile bool _triggerRequested;
    private static volatile bool _shutdownRequested;
    private static string? _lastTriggerToken;

    private static readonly string BridgeVersion =
        typeof(Program).Assembly
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?
            .InformationalVersion?.Split('+')[0]
        ?? "0.1.0";

    private static async Task<int> Main()
    {
        var provider = new UciProvider();
        var statusWriter = new StatusWriter();
        var consecutiveFailures = 0;
        _lastTriggerToken = ReadTriggerToken();
        StatusWriter.Log("INFO", "mihomo-bridge started");

        while (!_shutdownRequested)
        {
            var manual = _triggerRequested;
            _triggerRequested = false;

            BridgeConfig config;
            try
            {
                config = BridgeConfig.Load(provider);
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                var errorStatus = new RunStatus
                {
                    Version = BridgeVersion,
                    RunId = NewRunId(),
                    Timestamp = DateTimeOffset.Now.ToString("o"),
                    Trigger = manual ? "manual" : "timer",
                    Success = false,
                    Stage = "uci",
                    Error = $"uci: {ex.GetType().Name}: {ex.Message}",
                    ConsecutiveFailures = consecutiveFailures
                };
                SafeWriteStatus(statusWriter, errorStatus, "/var/run/mihomo_bridge/status.json");
                StatusWriter.Log("ERROR", errorStatus.Error!);
                await WaitWithTriggerAsync(30);
                continue;
            }

            if (!config.Enabled)
            {
                StatusWriter.Log("INFO", "disabled in UCI, waiting 30s");
                await WaitWithTriggerAsync(30);
                continue;
            }

            var status = await RunOnceAsync(provider, config, manual, consecutiveFailures);
            consecutiveFailures = status.Success ? 0 : consecutiveFailures + 1;
            status.ConsecutiveFailures = consecutiveFailures;
            status.IntervalMinutes = config.IntervalMinutes;
            status.NextRunSeconds = ComputeDelaySeconds(config, consecutiveFailures);
            SafeWriteStatus(statusWriter, status, ResolveStatePath(config.StateFile));

            if (Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_ONCE") == "1")
                break;

            await WaitWithTriggerAsync(status.NextRunSeconds);
        }

        StatusWriter.Log("INFO", "mihomo-bridge stopped");
        return 0;
    }

    private static async Task<RunStatus> RunOnceAsync(
        UciProvider provider, BridgeConfig config, bool force, int previousFailures)
    {
        var status = new RunStatus
        {
            Version = BridgeVersion,
            RunId = NewRunId(),
            Timestamp = DateTimeOffset.Now.ToString("o"),
            Trigger = force ? "manual" : "timer",
            DnsMode = config.DnsMode,
            Success = false,
            Stage = "start"
        };
        var statusWriter = new StatusWriter();
        var writer = new AtomicWriter();

        try
        {
            var resolver = new TargetPathResolver();
            var resolution = resolver.Resolve(config.OpenClashConfigPath ?? "", config.TargetDir);
            status.TargetPath = resolution.PrimaryPath;
            status.SecondaryPath = resolution.SecondaryPath;
            status.KernelPid = resolution.KernelPid;
            if (resolution.Warning is not null)
                status.Warnings.Add(resolution.Warning);

            status.Stage = "subscription";
            var subClient = new SubscriptionClient();
            var sub = await subClient.FetchAsync(config.SubscribeAddress ?? "", config.SubscribeUa, CancellationToken.None);
            status.SubscriptionHttpCode = sub.HttpStatus;
            status.SubscriptionBytes = sub.Bytes;
            status.SubscriptionElapsedMs = sub.ElapsedMs;
            status.SubscriptionSha256 = sub.Sha256;
            StatusWriter.Log("INFO", $"subscription http={sub.HttpStatus} bytes={sub.Bytes} elapsed={sub.ElapsedMs}ms sha={sub.Sha256[..12]}");

            status.Stage = "fingerprint";
            var fingerprintInput = string.Join("\n",
                sub.Sha256,
                config.CanonicalUciText,
                resolution.PrimaryPath,
                resolution.SecondaryPath ?? "");
            var fingerprint = Sha256Hex(fingerprintInput);
            status.Fingerprint = fingerprint;
            var fingerprintPath = ResolveStatePath(config.FingerprintFile);

            // The input fingerprint alone cannot detect an external rewrite of the target file
            // (OpenClash rebuilds the final config on start). Also require that the target file
            // still matches the output hash recorded on the last successful run.
            string? currentTargetSha = null;
            try
            {
                if (File.Exists(resolution.PrimaryPath))
                    currentTargetSha = Sha256Hex(File.ReadAllText(resolution.PrimaryPath));
            }
            catch (Exception ex)
            {
                StatusWriter.Log("WARN", $"cannot hash current target: {ex.Message}");
            }

            if (!force && File.Exists(fingerprintPath))
            {
                var lines = File.ReadAllText(fingerprintPath)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length >= 2 &&
                    string.Equals(lines[0], fingerprint, StringComparison.Ordinal) &&
                    currentTargetSha is not null &&
                    string.Equals(lines[1], currentTargetSha, StringComparison.Ordinal))
                {
                    status.Success = true;
                    status.Stage = "unchanged";
                    StatusWriter.Log("INFO", "fingerprint and target unchanged, skipped inject/write/reload");
                    return status;
                }
                if (lines.Length < 2 && string.Equals(lines[0], fingerprint, StringComparison.Ordinal))
                    StatusWriter.Log("INFO", "legacy fingerprint file, re-inject once");
            }

            status.Stage = "inject";
            var baseYaml = File.Exists(resolution.PrimaryPath)
                ? File.ReadAllText(resolution.PrimaryPath)
                : sub.Content;
            var mergedYaml = ConfigMerger.Build(baseYaml, sub.Content);
            var injector = new ConfigInjector(config.TargetDir);
            var (outputYaml, summary) = injector.Apply(mergedYaml, config);
            status.InjectionSummary = new List<string> { $"base={resolution.PrimaryPath}" }
                .Concat(summary.Applied).ToList();
            status.Warnings.AddRange(summary.Warnings);
            status.UciSummary = $"rule_ops={config.RuleOps.Count}, params={config.Params.Count}, dns_mode={config.DnsMode}";
            StatusWriter.Log("INFO", $"injected: {status.UciSummary}");

            status.Stage = "validate";
            var candidate = resolution.PrimaryPath + ".bridge.candidate";
            var backup = resolution.PrimaryPath + ".bridge.prev";
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            File.WriteAllText(candidate, outputYaml, new UTF8Encoding(false));

            var validatorCmd = Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_NO_VALIDATE") == "1"
                ? ""
                : config.ValidateCmd;
            var validator = new ConfigValidator();
            var validation = validator.Validate(validatorCmd, candidate, config.TargetDir);
            status.ValidationExecuted = validation.Executed;
            status.ValidationOk = validation.Ok;
            status.ValidationMessage = validation.Message;
            if (!validation.Ok)
            {
                TryDelete(candidate);
                status.Error = $"validation failed: {validation.Message}";
                StatusWriter.Log("ERROR", status.Error);
                return status;
            }

            status.Stage = "write";
            var content = File.ReadAllText(candidate);
            writer.WriteAtomic(resolution.PrimaryPath, content, backup);
            if (resolution.SecondaryPath is not null)
                writer.WriteAtomic(resolution.SecondaryPath, content, null);
            TryDelete(candidate);
            StatusWriter.Log("INFO", $"written {resolution.PrimaryPath} ({content.Length} chars)");

            status.Stage = "reload";
            var secret = !string.IsNullOrWhiteSpace(config.ApiSecretFromUci)
                ? config.ApiSecretFromUci
                : ExtractSecret(content);
            var apiHost = Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_API_HOST") ?? config.ApiHost;
            var apiPort = int.TryParse(Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_API_PORT"), out var port)
                ? port : config.ApiPort;
            var reloadClient = new ReloadClient();
            var reload = await reloadClient.ReloadAsync(apiHost, apiPort, secret, resolution.PrimaryPath, CancellationToken.None);
            status.ReloadStatus = reload.StatusCode;
            status.ReloadMessage = reload.Message;
            StatusWriter.Log("INFO", reload.Message);

            if (!reload.Success)
            {
                writer.Rollback(resolution.PrimaryPath, backup);
                if (resolution.SecondaryPath is not null)
                    writer.Rollback(resolution.SecondaryPath, backup);
                status.Error = $"hot reload failed, rolled back: {reload.Message}";
                StatusWriter.Log("ERROR", status.Error);
                return status;
            }

            writer.WriteAtomic(fingerprintPath, fingerprint + "\n" + Sha256Hex(content) + "\n", null);
            status.Success = true;
            status.Stage = "done";
            StatusWriter.Log("INFO", $"update done, fingerprint={fingerprint[..12]}");
            return status;
        }
        catch (SubscriptionException ex)
        {
            status.SubscriptionHttpCode = ex.StatusCode;
            status.SubscriptionBytes = ex.Bytes;
            status.SubscriptionElapsedMs = ex.ElapsedMs;
            status.Error = $"{status.Stage}: {ex.GetType().Name}: {ex.Message}";
            StatusWriter.Log("ERROR", status.Error);
            return status;
        }
        catch (Exception ex)
        {
            status.Error = $"{status.Stage}: {ex.GetType().Name}: {ex.Message}";
            StatusWriter.Log("ERROR", status.Error);
            return status;
        }
    }

    private static int ComputeDelaySeconds(BridgeConfig config, int consecutiveFailures)
    {
        if (consecutiveFailures <= 0)
            return config.IntervalMinutes * 60;
        if (consecutiveFailures == 1)
            return Math.Min(1, config.IntervalMinutes) * 60;
        var backoffMinutes = Math.Min(1 << Math.Min(consecutiveFailures - 1, 10), config.MaxBackoffMinutes);
        return Math.Min(backoffMinutes, config.IntervalMinutes) * 60;
    }

    private static async Task WaitWithTriggerAsync(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            CheckTriggerFile();
            if (_triggerRequested || _shutdownRequested)
                return;
            try { await Task.Delay(1000); }
            catch (TaskCanceledException) { return; }
        }
    }

    private static string? TriggerFilePath =>
        Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_TRIGGER_FILE") ?? "/var/run/mihomo_bridge/trigger";

    private static string? ReadTriggerToken()
    {
        try
        {
            return File.Exists(TriggerFilePath) ? File.ReadAllText(TriggerFilePath).Trim() : null;
        }
        catch (IOException) { return null; }
    }

    private static void CheckTriggerFile()
    {
        var token = ReadTriggerToken();
        if (!string.IsNullOrEmpty(token) && token != _lastTriggerToken)
        {
            _lastTriggerToken = token;
            if (string.Equals(token, "STOP", StringComparison.Ordinal))
            {
                _shutdownRequested = true;
                StatusWriter.Log("INFO", "stop requested via trigger file");
            }
            else
            {
                _triggerRequested = true;
                StatusWriter.Log("INFO", $"trigger file received: {token}");
            }
        }
    }

    private static string ResolveStatePath(string path)
    {
        var overrideDir = Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_STATE_DIR");
        if (string.IsNullOrEmpty(overrideDir))
            return path;
        return Path.Combine(overrideDir, Path.GetFileName(path));
    }

    private static void SafeWriteStatus(StatusWriter writer, RunStatus status, string path)
    {
        try { writer.Write(path, status); }
        catch (Exception ex) { StatusWriter.Log("WARN", $"status write failed: {ex.Message}"); }
    }

    private static string? ExtractSecret(string yaml)
    {
        var m = Regex.Match(yaml, @"^secret:\s*['""]?([^'""\s#]+)", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string Sha256Hex(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string NewRunId() => Guid.NewGuid().ToString("N")[..12];

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }
}
