using MihomoBridge.Uci;

namespace MihomoBridge.Models;

public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
}

public sealed record RuleOp(
    int Order,
    string Action,
    string? Match,
    string? Except,
    string? Value,
    string? Condition,
    string Label);

public sealed record ParamOverride(
    string Name,
    string Path,
    string Action,
    string Type,
    string? Value,
    string Label);

public sealed class BridgeConfig
{
    public required bool Enabled { get; init; }
    public required int IntervalMinutes { get; init; }
    public required string DnsMode { get; init; }
    public required string ApiHost { get; init; }
    public required int ApiPort { get; init; }
    public required string TargetDir { get; init; }
    public required string StateFile { get; init; }
    public required string FingerprintFile { get; init; }
    public required string ValidateCmd { get; init; }
    public required int MaxBackoffMinutes { get; init; }
    public required string? OpenClashConfigPath { get; init; }
    public required string? SubscribeAddress { get; init; }
    public required string? SubscribeUa { get; init; }
    public required string? ApiSecretFromUci { get; init; }
    public required DnsOptions Dns { get; init; }
    public required IReadOnlyList<RuleOp> RuleOps { get; init; }
    public required IReadOnlyList<ParamOverride> Params { get; init; }
    public required string CanonicalUciText { get; init; }

    public static BridgeConfig Load(UciProvider provider)
    {
        var uci = provider.Read("mihomo_bridge");
        var global = uci.Section("mihomo_bridge.global")
            ?? throw new ConfigException("missing section mihomo_bridge.global");

        var interval = ReadInt(global, "interval_minutes", 30);
        if (interval is < 1 or > 1440)
            throw new ConfigException($"interval_minutes out of range (1..1440): {interval}");

        var dnsMode = (global.Get("dns_mode") ?? "fake-ip").Trim();
        if (dnsMode is not ("fake-ip" or "redir-host"))
            throw new ConfigException($"invalid dns_mode: {dnsMode}");

        var dnsSection = uci.Section("mihomo_bridge.dns");
        var dns = new DnsOptions(
            EnhancedMode: dnsSection?.Get("enhanced_mode") ?? dnsMode,
            RemoveFakeIpFieldsInRedirHost: ReadBool(dnsSection, "remove_fake_ip_fields_in_redir_host", true),
            Remove19818RejectInRedirHost: ReadBool(dnsSection, "remove_19818_reject_in_redir_host", true),
            EnsureSnifferInRedirHost: ReadBool(dnsSection, "ensure_sniffer_in_redir_host", true));

        var ruleOps = uci.OfType("rule_op")
            .Select(s => new RuleOp(
                Order: ReadInt(s, "order", 100),
                Action: (s.Get("action") ?? "append").Trim(),
                Match: s.Get("match"),
                Except: s.Get("except"),
                Value: s.Get("value"),
                Condition: s.Get("condition"),
                Label: s.Key))
            .Where(r => IsValidRuleOp(r))
            .OrderBy(r => r.Order)
            .ThenBy(r => r.Label, StringComparer.Ordinal)
            .ToList();

        var parameters = uci.OfType("param")
            .Select(s => new ParamOverride(
                Name: s.Get("name") ?? s.Key,
                Path: s.Get("path") ?? "",
                Action: (s.Get("action") ?? "set").Trim(),
                Type: (s.Get("type") ?? "string").Trim(),
                Value: s.Get("value"),
                Label: s.Key))
            .Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .ToList();

        string? openClashConfigPath = null;
        string? subscribeAddress = null;
        string? subscribeUa = null;
        string? apiSecret = null;
        string? openClashOperationMode = null;
        try
        {
            var oc = provider.Read("openclash");
            openClashConfigPath = oc.Get("openclash.config", "config_path");
            subscribeAddress = oc.Get("openclash.@config_subscribe[0]", "address");
            subscribeUa = oc.Get("openclash.@config_subscribe[0]", "sub_ua");
            apiSecret = oc.Get("openclash.config", "dashboard_password");
            openClashOperationMode = oc.Get("openclash.config", "operation_mode");
        }
        catch (Exception)
        {
            // OpenClash UCI may be temporarily unavailable; target resolver will report the failure.
        }

        // OpenClash owns the DNS mode switch (fake-ip / redir-host). Follow it so switching
        // the mode in OpenClash UI is never reverted by the bridge's DNS adjustments.
        var effectiveDnsMode = openClashOperationMode is "fake-ip" or "redir-host"
            ? openClashOperationMode
            : dns.EnhancedMode is "fake-ip" or "redir-host" ? dns.EnhancedMode : dnsMode;
        dns = dns with { EnhancedMode = effectiveDnsMode };

        return new BridgeConfig
        {
            Enabled = ReadBool(global, "enabled", true),
            IntervalMinutes = interval,
            DnsMode = effectiveDnsMode,
            ApiHost = global.Get("api_host") ?? "127.0.0.1",
            ApiPort = ReadInt(global, "api_port", 9090),
            TargetDir = global.Get("target_dir") ?? "/etc/openclash",
            StateFile = global.Get("state_file") ?? "/var/run/mihomo_bridge/status.json",
            FingerprintFile = global.Get("fingerprint_file") ?? "/var/run/mihomo_bridge/last_fingerprint",
            ValidateCmd = global.Get("validate_cmd") ?? "/etc/openclash/clash",
            MaxBackoffMinutes = ReadInt(global, "max_backoff_minutes", 30),
            OpenClashConfigPath = openClashConfigPath,
            SubscribeAddress = subscribeAddress,
            SubscribeUa = subscribeUa,
            ApiSecretFromUci = apiSecret,
            Dns = dns,
            RuleOps = ruleOps,
            Params = parameters,
            CanonicalUciText = uci.ToCanonicalText()
        };
    }

    private static bool IsValidRuleOp(RuleOp r)
    {
        return r.Action is "replace" or "delete" or "insert" or "insert_before" or "insert_before_if_absent" or "append"
            && !string.IsNullOrWhiteSpace(r.Match)
            && (r.Action == "delete" || !string.IsNullOrWhiteSpace(r.Value));
    }

    private static int ReadInt(UciSection? section, string option, int fallback)
    {
        var raw = section?.Get(option);
        return int.TryParse(raw, out var v) ? v : fallback;
    }

    private static bool ReadBool(UciSection? section, string option, bool fallback)
    {
        var raw = section?.Get(option);
        if (raw is null) return fallback;
        return raw is "1" or "true" or "True" or "yes" or "on";
    }
}

public sealed record DnsOptions(
    string EnhancedMode,
    bool RemoveFakeIpFieldsInRedirHost,
    bool Remove19818RejectInRedirHost,
    bool EnsureSnifferInRedirHost);
