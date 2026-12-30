using System.Text.RegularExpressions;
using MihomoBridge.Models;
using YamlDotNet.RepresentationModel;

namespace MihomoBridge.Core;

public sealed class ConfigInjector
{
    private readonly string _targetDir;

    public ConfigInjector(string targetDir)
    {
        _targetDir = targetDir;
    }

    public (string Yaml, InjectionSummary Summary) Apply(string subscriptionYaml, BridgeConfig config)
    {
        var applied = new List<string>();
        var warnings = new List<string>();
        var stream = YamlEditor.Parse(subscriptionYaml);
        var root = YamlEditor.Root(stream);

        foreach (var op in config.RuleOps)
        {
            if (!ConditionSatisfied(op.Condition))
            {
                applied.Add($"rule_op {op.Label}: skipped (condition {op.Condition} not met)");
                continue;
            }
            var count = ApplyRuleOp(root, op);
            applied.Add($"rule_op {op.Label}: {op.Action} matched={count}");
        }

        // Root-level resets (e.g. replacing the whole sniffer node) must run before
        // the params that populate it, regardless of UCI section order.
        var orderedParams = config.Params
            .OrderBy(p => p.Action == "delete" &&
                          !p.Path.Contains('.', StringComparison.Ordinal) &&
                          !p.Path.Contains('[', StringComparison.Ordinal) ? 0 : 1)
            .ToList();

        foreach (var param in orderedParams)
        {
            var count = ApplyParam(root, param);
            applied.Add($"param {param.Label}: {param.Action} {param.Path} count={count}");
            if (count == 0 && param.Action != "delete")
                warnings.Add($"param {param.Label} path {param.Path} matched no target");
        }

        ApplyDnsMode(root, config, applied, warnings);

        return (YamlEditor.Serialize(stream), new InjectionSummary(applied, warnings));
    }

    private bool ConditionSatisfied(string? condition)
    {
        if (string.IsNullOrWhiteSpace(condition))
            return true;
        if (condition == "geosite_dat_exists")
        {
            var custom = Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_GEOSITE_PATH");
            if (!string.IsNullOrEmpty(custom))
                return File.Exists(custom);
            return File.Exists(Path.Combine(_targetDir, "GeoSite.dat")) ||
                   File.Exists(Path.Combine(_targetDir, "geosite.dat"));
        }
        return false;
    }

    private static int ApplyRuleOp(YamlMappingNode root, RuleOp op)
    {
        if (!root.Children.TryGetValue(new YamlScalarNode("rules"), out var rulesNode) ||
            rulesNode is not YamlSequenceNode rules)
            return 0;

        var match = new Regex(op.Match!, RegexOptions.Compiled | RegexOptions.CultureInvariant);
        var except = string.IsNullOrWhiteSpace(op.Except)
            ? null
            : new Regex(op.Except, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        switch (op.Action)
        {
            case "replace":
            {
                var count = 0;
                foreach (var item in rules)
                {
                    if (item is YamlScalarNode scalar && scalar.Value is not null &&
                        match.IsMatch(StripLeadingDash(scalar.Value)))
                    {
                        scalar.Value = StripLeadingDash(op.Value!);
                        count++;
                    }
                }
                return count;
            }
            case "delete":
            {
                var kept = new YamlSequenceNode();
                var count = 0;
                foreach (var item in rules)
                {
                    var line = item is YamlScalarNode scalar && scalar.Value is not null
                        ? StripLeadingDash(scalar.Value) : "";
                    if (match.IsMatch(line) && (except is null || !except.IsMatch(line)))
                    {
                        count++;
                        continue;
                    }
                    kept.Children.Add(item);
                }
                ReplaceRules(root, kept);
                return count;
            }
            case "insert":
            {
                rules.Children.Insert(0, new YamlScalarNode(StripLeadingDash(op.Value!)));
                return 1;
            }
            case "append":
            {
                rules.Children.Add(new YamlScalarNode(StripLeadingDash(op.Value!)));
                return 1;
            }
            case "insert_before":
            {
                for (var i = 0; i < rules.Children.Count; i++)
                {
                    if (rules.Children[i] is YamlScalarNode scalar && scalar.Value is not null &&
                        match.IsMatch(StripLeadingDash(scalar.Value)))
                    {
                        rules.Children.Insert(i, new YamlScalarNode(StripLeadingDash(op.Value!)));
                        return 1;
                    }
                }
                rules.Children.Add(new YamlScalarNode(StripLeadingDash(op.Value!)));
                return 1;
            }
            case "insert_before_if_absent":
            {
                var ruleText = StripLeadingDash(op.Value!);
                var exists = rules.Children.Any(item =>
                    item is YamlScalarNode existing && existing.Value is not null &&
                    string.Equals(StripLeadingDash(existing.Value), ruleText, StringComparison.Ordinal));
                if (exists)
                    return 0;
                for (var i = 0; i < rules.Children.Count; i++)
                {
                    if (rules.Children[i] is YamlScalarNode scalar && scalar.Value is not null &&
                        match.IsMatch(StripLeadingDash(scalar.Value)))
                    {
                        rules.Children.Insert(i, new YamlScalarNode(ruleText));
                        return 1;
                    }
                }
                rules.Children.Add(new YamlScalarNode(ruleText));
                return 1;
            }
            default:
                return 0;
        }
    }

    private static int ApplyParam(YamlMappingNode root, ParamOverride param)
    {
        if (param.Action == "delete")
            return YamlEditor.DeletePath(root, param.Path);

        if (param.Path.Contains("[", StringComparison.Ordinal))
        {
            return YamlEditor.SetPathInSequences(root, param.Path, _ => ConvertValue(param.Value ?? "", param.Type));
        }

        YamlNode node = param.Type is "string_list" or "int_list"
            ? YamlEditor.MakeSequence((param.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), param.Type)
            : YamlEditor.MakeScalar(ConvertValue(param.Value ?? "", param.Type), param.Type);

        if (param.Action == "merge_list" && node is YamlSequenceNode incoming &&
            YamlEditor.GetPath(root, param.Path) is YamlSequenceNode existing)
        {
            foreach (var item in incoming)
            {
                if (!existing.Children.Any(c => c.ToString() == item.ToString()))
                    existing.Children.Add(item);
            }
            return incoming.Children.Count;
        }

        return YamlEditor.SetPath(root, param.Path, node);
    }

    private static string ConvertValue(string value, string type)
    {
        if (type == "bool")
            return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" ? "true" : "false";
        return value;
    }

    private void ApplyDnsMode(YamlMappingNode root, BridgeConfig config, List<string> applied, List<string> warnings)
    {
        var mode = config.Dns.EnhancedMode;
        var dns = YamlEditor.GetOrCreateMap(root, "dns");
        YamlEditor.SetPath(root, "dns.enhanced-mode", new YamlScalarNode(mode));
        applied.Add($"dns.enhanced-mode={mode}");

        if (mode != "redir-host")
            return;

        if (config.Dns.RemoveFakeIpFieldsInRedirHost)
        {
            foreach (var path in new[] { "dns.fake-ip-range", "dns.fake-ip-range6", "dns.fake-ip-filter", "fake-ip-filter" })
            {
                var removed = YamlEditor.DeletePath(root, path);
                if (removed > 0)
                    applied.Add($"removed {path}");
            }
        }

        if (config.Dns.Remove19818RejectInRedirHost &&
            root.Children.TryGetValue(new YamlScalarNode("rules"), out var rulesNode) &&
            rulesNode is YamlSequenceNode rules)
        {
            var kept = new YamlSequenceNode();
            var count = 0;
            foreach (var item in rules)
            {
                if (item is YamlScalarNode scalar && scalar.Value is not null &&
                    scalar.Value.Contains("198.18.0.1/16,REJECT", StringComparison.Ordinal))
                {
                    count++;
                    continue;
                }
                kept.Children.Add(item);
            }
            if (count > 0)
            {
                ReplaceRules(root, kept);
                applied.Add($"removed {count} 198.18.0.1/16,REJECT rule(s)");
            }
        }

        if (config.Dns.EnsureSnifferInRedirHost)
        {
            var sniffer = YamlEditor.GetOrCreateMap(root, "sniffer");
            sniffer.Children[new YamlScalarNode("enable")] = new YamlScalarNode("true");
            applied.Add("sniffer.enable=true (redir-host requirement)");
        }
        else
        {
            warnings.Add("redir-host enabled without ensure_sniffer; domain rules may not match pure-IP connections");
        }
    }

    private static void ReplaceRules(YamlMappingNode root, YamlSequenceNode rules)
    {
        root.Children[new YamlScalarNode("rules")] = rules;
    }

    private static string StripLeadingDash(string value)
    {
        var s = value.Trim();
        return s.StartsWith("- ", StringComparison.Ordinal) ? s[2..].Trim() : s;
    }
}
