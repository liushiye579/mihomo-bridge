using YamlDotNet.RepresentationModel;

namespace MihomoBridge.Core;

/// <summary>
/// Rebuilds the Mihomo configuration by replacing only subscription-owned keys
/// inside the current OpenClash final config, preserving OpenClash-owned
/// settings such as tun, ports, DNS hijack, secret and external-ui.
/// </summary>
public static class ConfigMerger
{
    private static readonly string[] SubscriptionKeys =
    {
        "proxies", "proxy-providers", "proxy-groups", "rules", "rule-providers", "listeners"
    };

    public static string Build(string baseYaml, string subscriptionYaml)
    {
        var baseStream = YamlEditor.Parse(baseYaml);
        var subStream = YamlEditor.Parse(subscriptionYaml);
        var baseRoot = YamlEditor.Root(baseStream);
        var subRoot = YamlEditor.Root(subStream);

        foreach (var key in SubscriptionKeys)
        {
            var keyNode = new YamlScalarNode(key);
            if (subRoot.Children.TryGetValue(keyNode, out var subValue))
                baseRoot.Children[keyNode] = subValue;
            else
                baseRoot.Children.Remove(keyNode);
        }

        return YamlEditor.Serialize(baseStream);
    }
}
