namespace MihomoBridge.Uci;

public sealed class UciSection
{
    public required string Key { get; init; }
    public required string Type { get; init; }
    public string? Name { get; init; }
    public Dictionary<string, List<string>> Values { get; } = new(StringComparer.Ordinal);

    public string? Get(string option)
    {
        return Values.TryGetValue(option, out var list) && list.Count > 0 ? list[^1] : null;
    }

    public IReadOnlyList<string> GetList(string option)
    {
        return Values.TryGetValue(option, out var list) ? list : Array.Empty<string>();
    }
}

public sealed class UciDocument
{
    private readonly Dictionary<string, UciSection> _sections = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, UciSection> Sections => _sections;

    public static UciDocument Parse(IEnumerable<string> lines, string? defaultPackage = null)
    {
        var doc = new UciDocument();
        var anonymousCounters = new Dictionary<string, int>(StringComparer.Ordinal);
        var currentSectionKey = "";

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r', '\n').Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            if (line.StartsWith("config ", StringComparison.Ordinal) && defaultPackage is not null)
            {
                var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    continue;
                var type = parts[1];
                var name = parts.Length >= 3 ? Unquote(parts[2]) : null;
                if (!anonymousCounters.TryGetValue(type, out var idx))
                    idx = 0;
                var key = name ?? $"@{type}[{idx}]";
                if (name is null)
                    anonymousCounters[type] = idx + 1;
                currentSectionKey = $"{defaultPackage}.{key}";
                doc._sections[currentSectionKey] = new UciSection
                {
                    Key = key,
                    Type = type,
                    Name = name
                };
                continue;
            }

            if ((line.StartsWith("option ", StringComparison.Ordinal) ||
                 line.StartsWith("list ", StringComparison.Ordinal)) &&
                defaultPackage is not null && currentSectionKey.Length > 0)
            {
                var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3)
                    continue;
                var option = parts[1];
                var rawValue = parts[2];
                string value;
                if (rawValue.Length > 0 && rawValue[0] is '\'' or '"')
                {
                    var quote = rawValue[0];
                    var end = rawValue.LastIndexOf(quote);
                    value = end > 0 ? rawValue[1..end] : rawValue[1..];
                }
                else
                {
                    var eqOpt = rawValue.IndexOf('=');
                    value = eqOpt >= 0 ? rawValue[(eqOpt + 1)..] : rawValue;
                }
                AddValue(doc._sections[currentSectionKey], option, value);
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            var left = line[..eq];
            var val = Unquote(line[(eq + 1)..]);
            var firstDot = left.IndexOf('.');
            if (firstDot <= 0)
                continue;

            var pkg = left[..firstDot];
            var rest = left[(firstDot + 1)..];
            var lastDot = rest.LastIndexOf('.');

            if (lastDot < 0)
            {
                var secKey = $"{pkg}.{rest}";
                doc._sections[secKey] = new UciSection
                {
                    Key = rest,
                    Type = val,
                    Name = rest.StartsWith('@') ? null : rest
                };
            }
            else
            {
                var secKey = rest[..lastDot];
                var option = rest[(lastDot + 1)..];
                if (!doc._sections.TryGetValue($"{pkg}.{secKey}", out var section))
                {
                    section = new UciSection { Key = secKey, Type = secKey, Name = null };
                    doc._sections[$"{pkg}.{secKey}"] = section;
                }
                AddValue(section, option, val);
            }
        }

        return doc;
    }

    public static UciDocument ParseText(string text, string? defaultPackage = null)
    {
        return Parse(text.Split('\n'), defaultPackage);
    }

    private static void AddValue(UciSection section, string option, string value)
    {
        if (!section.Values.TryGetValue(option, out var list))
        {
            list = new List<string>();
            section.Values[option] = list;
        }
        list.Add(value);
    }

    public UciSection? Section(string sectionKey)
    {
        return _sections.TryGetValue(sectionKey, out var s) ? s : null;
    }

    public string? Get(string sectionKey, string option)
    {
        return Section(sectionKey)?.Get(option);
    }

    public IEnumerable<UciSection> OfType(string type)
    {
        return _sections.Values.Where(s => string.Equals(s.Type, type, StringComparison.Ordinal));
    }

    public string ToCanonicalText()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var section in _sections.Values.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            sb.Append(section.Key).Append('=').Append(section.Type).Append('\n');
            foreach (var option in section.Values.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                foreach (var v in option.Value)
                    sb.Append(section.Key).Append('.').Append(option.Key).Append('=').Append(Quote(v)).Append('\n');
            }
        }
        return sb.ToString();
    }

    private static string Unquote(string raw)
    {
        var s = raw.Trim();
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
            return s[1..^1];
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            return s[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
        return s;
    }

    private static string Quote(string value)
    {
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }
}
