using System.Text.Json;
using System.Text.Json.Serialization;

namespace MihomoBridge.Models;

public sealed class RunStatus
{
    public string Version { get; set; } = "";
    public string RunId { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string Trigger { get; set; } = "";
    public bool Success { get; set; }
    public string Stage { get; set; } = "";
    public int SubscriptionHttpCode { get; set; }
    public int SubscriptionBytes { get; set; }
    public long SubscriptionElapsedMs { get; set; }
    public string? SubscriptionSha256 { get; set; }
    public string? TargetPath { get; set; }
    public string? SecondaryPath { get; set; }
    public int? KernelPid { get; set; }
    public string DnsMode { get; set; } = "";
    public List<string> InjectionSummary { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string? UciSummary { get; set; }
    public bool ValidationExecuted { get; set; }
    public bool ValidationOk { get; set; }
    public string? ValidationMessage { get; set; }
    public int ReloadStatus { get; set; }
    public string? ReloadMessage { get; set; }
    public string? Fingerprint { get; set; }
    public string? Error { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int IntervalMinutes { get; set; }
    public int NextRunSeconds { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RunStatus))]
internal partial class StatusJsonContext : JsonSerializerContext { }
