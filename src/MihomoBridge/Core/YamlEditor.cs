using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MihomoBridge.Core;

public sealed record InjectionSummary(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings)
{
    public static InjectionSummary Empty => new(Array.Empty<string>(), Array.Empty<string>());
}

public sealed class YamlEditor
{
    public static YamlStream Parse(string yaml)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(yaml);
        stream.Load(reader);
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode)
            throw new InvalidOperationException("YAML root must be a mapping");
        return stream;
    }

    public static string Serialize(YamlStream stream)
    {
        using var writer = new StringWriter();
        stream.Save(writer, false);
        return writer.ToString();
    }

    public static YamlMappingNode Root(YamlStream stream) => (YamlMappingNode)stream.Documents[0].RootNode;

    public static YamlMappingNode GetOrCreateMap(YamlMappingNode parent, string key)
    {
        var keyNode = new YamlScalarNode(key);
        if (parent.Children.TryGetValue(keyNode, out var existing) && existing is YamlMappingNode map)
            return map;
        var created = new YamlMappingNode();
        parent.Children[keyNode] = created;
        return created;
    }

    public static YamlNode? GetPath(YamlMappingNode root, string path)
    {
        var segments = ParsePath(path);
        YamlNode current = root;
        foreach (var seg in segments)
        {
            if (seg.Filter is not null)
            {
                if (current is not YamlSequenceNode seq)
                    return null;
                var matched = seq.OfType<YamlMappingNode>()
                    .Where(m => MatchesFilter(m, seg.Filter))
                    .ToList();
                if (matched.Count == 0)
                    return null;
                current = matched[0];
                continue;
            }

            if (seg.FilteredBy is not null)
            {
                if (current is not YamlSequenceNode seq)
                    return null;
                var items = seq.OfType<YamlMappingNode>()
                    .Where(m => MatchesFilter(m, seg.FilteredBy!))
                    .ToList();
                if (items.Count == 0)
                    return null;
                var next = new YamlSequenceNode();
                foreach (var item in items)
                {
                    if (item.Children.TryGetValue(new YamlScalarNode(seg.Key!), out var child))
                        next.Children.Add(child);
                }
                return next;
            }

            if (current is not YamlMappingNode map)
                return null;
            if (!map.Children.TryGetValue(new YamlScalarNode(seg.Key!), out var nextNode))
                return null;
            current = nextNode;
        }
        return current;
    }

    public static int SetPath(YamlMappingNode root, string path, YamlNode value)
    {
        var segments = ParsePath(path);
        var targets = ResolveTargets(root, segments);
        var count = 0;
        foreach (var (parent, key) in targets)
        {
            var keyNode = new YamlScalarNode(key);
            if (parent.Children.TryGetValue(keyNode, out var existing))
            {
                PreserveScalarStyle(existing, value);
            }
            parent.Children[keyNode] = value;
            count++;
        }
        return count;
    }

    public static int SetPathInSequences(YamlMappingNode root, string path, Func<string, string> valueFactory)
    {
        var segments = ParsePath(path);
        var count = 0;
        YamlNode current = root;

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            if (seg.Filter is not null)
            {
                YamlSequenceNode seq;
                if (current is YamlMappingNode mapNode)
                {
                    if (!mapNode.Children.TryGetValue(new YamlScalarNode(seg.Key!), out var seqNode) ||
                        seqNode is not YamlSequenceNode mappedSeq)
                        return 0;
                    seq = mappedSeq;
                }
                else if (current is YamlSequenceNode directSeq)
                {
                    seq = directSeq;
                }
                else
                {
                    return 0;
                }
                foreach (var item in seq.OfType<YamlMappingNode>().Where(m => MatchesFilter(m, seg.Filter)))
                {
                    var rest = new List<PathSegment>(segments.Skip(i + 1));
                    count += SetPath(item, BuildPath(rest), valueFactory);
                }
                return count;
            }
            if (seg.FilteredBy is not null)
                return 0;

            if (current is not YamlMappingNode map)
                return 0;
            var keyNode = new YamlScalarNode(seg.Key!);
            if (!map.Children.TryGetValue(keyNode, out var nextNode))
                return 0;
            current = nextNode;
        }
        return count;
    }

    public static int DeletePath(YamlMappingNode root, string path)
    {
        var segments = ParsePath(path);
        var targets = ResolveTargets(root, segments);
        var count = 0;
        foreach (var (parent, key) in targets)
        {
            if (parent.Children.Remove(new YamlScalarNode(key)))
                count++;
        }
        return count;
    }

    public static YamlScalarNode MakeScalar(string value, string type)
    {
        switch (type)
        {
            case "bool":
                return new YamlScalarNode(value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                          value == "1" ? "true" : "false");
            case "int":
            case "int_list":
            case "string_list":
                return new YamlScalarNode(value);
            default:
                return NeedsQuotes(value)
                    ? new YamlScalarNode(value) { Style = ScalarStyle.SingleQuoted }
                    : new YamlScalarNode(value);
        }
    }

    public static YamlSequenceNode MakeSequence(IEnumerable<string> values, string type)
    {
        var seq = new YamlSequenceNode();
        foreach (var v in values)
            seq.Children.Add(MakeScalar(v.Trim(), type == "int_list" ? "int" : "string"));
        return seq;
    }

    private static int SetPath(YamlMappingNode node, string path, Func<string, string> valueFactory)
    {
        var segments = ParsePath(path);
        if (segments.Count != 1 || segments[0].Key is null)
            return 0;
        var key = new YamlScalarNode(segments[0].Key);
        if (node.Children.TryGetValue(key, out var existing) && existing is YamlScalarNode scalar)
        {
            var updated = valueFactory(scalar.Value ?? "");
            PreserveScalarStyle(scalar, new YamlScalarNode(updated));
            scalar.Value = updated;
            return 1;
        }
        node.Children[key] = new YamlScalarNode(valueFactory(""));
        return 1;
    }

    private static List<(YamlMappingNode Parent, string Key)> ResolveTargets(YamlMappingNode root, List<PathSegment> segments)
    {
        var currentNodes = new List<YamlNode> { root };
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var next = new List<YamlNode>();

            if (seg.Filter is not null)
            {
                foreach (var node in currentNodes)
                {
                    if (node is YamlSequenceNode seq)
                        next.AddRange(seq.OfType<YamlMappingNode>().Where(m => MatchesFilter(m, seg.Filter)));
                }
                continue;
            }

            if (seg.FilteredBy is not null)
                return new List<(YamlMappingNode, string)>();

            var isLast = i == segments.Count - 1;
            var leaves = new List<(YamlMappingNode, string)>();
            foreach (var node in currentNodes)
            {
                if (node is not YamlMappingNode map)
                    continue;
                var keyNode = new YamlScalarNode(seg.Key!);
                if (isLast)
                {
                    leaves.Add((map, seg.Key!));
                }
                else if (map.Children.TryGetValue(keyNode, out var child))
                {
                    next.Add(child);
                }
                else if (segments[i + 1].Key is not null && segments[i + 1].Filter is null && segments[i + 1].FilteredBy is null)
                {
                    var created = new YamlMappingNode();
                    map.Children[keyNode] = created;
                    next.Add(created);
                }
            }
            if (isLast)
                return leaves;
            currentNodes = next;
        }
        return new List<(YamlMappingNode, string)>();
    }

    private static bool MatchesFilter(YamlMappingNode item, (string Key, string Value)? filter)
    {
        if (filter is null)
            return false;
        if (!item.Children.TryGetValue(new YamlScalarNode(filter.Value.Key), out var node))
            return false;
        return node is YamlScalarNode scalar &&
               string.Equals(scalar.Value?.Trim(), filter.Value.Value, StringComparison.Ordinal);
    }

    private static void PreserveScalarStyle(YamlNode source, YamlNode destination)
    {
        if (source is YamlScalarNode src && destination is YamlScalarNode dst && src.Style != ScalarStyle.Any)
            dst.Style = src.Style;
    }

    private static string BuildPath(IEnumerable<PathSegment> segments)
    {
        return string.Join(".", segments.Select(s =>
            s.Key is not null ? s.Key :
            s.FilteredBy is not null ? $"[{s.FilteredBy.Value.Key}={s.FilteredBy.Value.Value}]" : ""));
    }

    private sealed record PathSegment(
        string? Key,
        (string Key, string Value)? Filter = null,
        (string Key, string Value)? FilteredBy = null);

    private static List<PathSegment> ParsePath(string path)
    {
        var result = new List<PathSegment>();
        foreach (var raw in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var open = raw.IndexOf('[');
            if (open < 0)
            {
                result.Add(new PathSegment(raw.Trim()));
                continue;
            }
            var close = raw.IndexOf(']', open);
            if (close < 0)
                throw new FormatException($"Invalid path segment: {raw}");

            var key = raw[..open].Trim();
            var filterText = raw[(open + 1)..close];
            var eq = filterText.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"Invalid path filter: {raw}");
            var filter = (filterText[..eq].Trim(), filterText[(eq + 1)..].Trim());
            if (string.IsNullOrEmpty(key))
                result.Add(new PathSegment(null, FilteredBy: filter));
            else
                result.Add(new PathSegment(key, Filter: filter));
        }
        return result;
    }

    private static bool NeedsQuotes(string value)
    {
        if (string.IsNullOrEmpty(value)) return true;
        if (value.Trim() != value) return true;
        if (value.Contains(": ") || value.Contains(" #") || value.Contains('#'))
            return true;
        if (value.IndexOfAny(new[] { '[', ']', '{', '}', ',', '&', '*', '!', '|', '>', '\'', '"', '%', '@', '`' }) >= 0)
            return true;
        if (value is "true" or "false" or "null" or "~" or "yes" or "no" or "on" or "off")
            return true;
        if (double.TryParse(value, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out _))
            return true;
        return false;
    }
}
