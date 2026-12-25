namespace Nimbus.Plugins.Abstractions;

/// <summary>
/// 插件自带的 Skill：目录里需要包含 SKILL.md。
/// DirectoryPath 可以写绝对路径，也可以写相对插件目录的路径。
/// </summary>
public sealed record PluginSkill(string Name, string DirectoryPath, string Description = "")
{
    public string SkillFilePath => Path.Combine(DirectoryPath, "SKILL.md");
}

/// <summary>
/// Skill 扩展点：插件把自带的 Skill 交给宿主，由宿主挂到 Skill 目录（~/.claude/skills）
/// 并在插件中心的 Skill 分类里展示、随插件一起卸载。
/// </summary>
public interface ISkillProvider
{
    IEnumerable<PluginSkill> GetSkills(IPluginContext context);
}

/// <summary>插件提供的 MCP 服务器：字段与设置里的 MCP 配置同构，由插件声明默认值。</summary>
public sealed record PluginMcpServer
{
    /// <summary>服务器名；注入时会加上插件前缀，避免与用户自己的配置重名。</summary>
    public required string Name { get; init; }

    /// <summary>"stdio" 或 "http"。</summary>
    public string Transport { get; init; } = "stdio";

    public string Command { get; init; } = "";

    public IReadOnlyList<string> Args { get; init; } = [];

    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>();

    public string Url { get; init; } = "";

    /// <summary>插件自己的启用开关；false 时不注入会话。</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// MCP 扩展点：插件注册自己的 MCP 服务器，会话启动时和用户配置的服务器一起注入。
/// 这些服务器不写入 settings.json，插件卸载后自动消失。
/// </summary>
public interface IMcpServerProvider
{
    IEnumerable<PluginMcpServer> GetMcpServers(IPluginContext context);
}
