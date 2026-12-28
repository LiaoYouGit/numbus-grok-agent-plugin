using System.Text;

namespace Nimbus.Plugins.Abstractions;

/// <summary>要写入 TOML 配置的一个段；<see cref="Body"/> 是不含段头的正文。</summary>
public sealed record TomlSection(string Name, string Body);

/// <summary>
/// 改写 Agent 自己的 TOML 配置文件（如 grok 的 <c>config.toml</c>）：
/// 只替换调用方指定的段，文件里的其它段（版本、安装器、市场源等）原样保留。
/// 插件与宿主共用，避免各自实现一套「读-改-写」。
/// </summary>
public static class TomlSectionWriter
{
    /// <summary>
    /// 先把 <paramref name="removedPrefixes"/> 命中的段整段移除，再追加 <paramref name="sections"/>。
    /// 前缀按段名边界匹配：<c>models</c> 只匹配 <c>[models]</c>、<c>[models.x]</c>，不会误删 <c>[modelsx]</c>。
    /// </summary>
    public static void Write(
        string path,
        IReadOnlyCollection<string> removedPrefixes,
        IReadOnlyCollection<TomlSection> sections)
    {
        var existing = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        var builder = new StringBuilder(Strip(existing, removedPrefixes).TrimEnd());

        foreach (var section in sections)
        {
            if (builder.Length > 0)
            {
                if (builder[^1] != '\n')
                {
                    builder.AppendLine();
                }

                builder.AppendLine();
            }

            builder.Append('[').Append(section.Name).Append(']').AppendLine();
            var body = section.Body.TrimEnd();
            if (body.Length > 0)
            {
                builder.AppendLine(body);
            }
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, builder.ToString());
    }

    /// <summary>按 TOML 基本字符串转义，返回带引号的字面量。</summary>
    public static string Quote(string? value)
    {
        var builder = new StringBuilder("\"");
        foreach (var ch in value ?? string.Empty)
        {
            switch (ch)
            {
                case '\\': builder.Append(@"\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (ch < ' ')
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static string Strip(string text, IReadOnlyCollection<string> prefixes)
    {
        if (prefixes.Count == 0)
        {
            return text;
        }

        var result = new StringBuilder();
        var skipping = false;

        foreach (var line in text.Split('\n'))
        {
            if (TryReadSectionName(line.Trim(), out var name))
            {
                skipping = prefixes.Any(prefix => IsSameOrChild(name, prefix));
            }

            if (!skipping)
            {
                result.Append(line).Append('\n');
            }
        }

        return result.ToString();
    }

    private static bool IsSameOrChild(string name, string prefix) =>
        name.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);

    /// <summary>读出 <c>[section]</c> / <c>[[array]]</c> 的段名；普通行返回 false。</summary>
    private static bool TryReadSectionName(string trimmedLine, out string name)
    {
        name = string.Empty;
        if (!trimmedLine.StartsWith('['))
        {
            return false;
        }

        var isArray = trimmedLine.StartsWith("[[", StringComparison.Ordinal);
        var open = isArray ? 2 : 1;
        var close = isArray ? "]]" : "]";
        if (trimmedLine.Length <= open || !trimmedLine.EndsWith(close, StringComparison.Ordinal))
        {
            return false;
        }

        name = trimmedLine[open..^close.Length].Trim().Trim('"', '\'');
        return true;
    }
}
