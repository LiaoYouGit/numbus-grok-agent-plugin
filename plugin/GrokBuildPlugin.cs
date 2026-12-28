using System.IO;
using Nimbus.Plugins.Abstractions;

namespace Nimbus.Plugin.GrokBuild;

/// <summary>
/// Grok Build Agent 插件：以官方 CLI 为运行时，声明安装器、AgentProfile 与适配器。
/// 配置与记忆统一落在 <c>~/.nimbus/agents/grok-build</c>（通过 GROK_HOME 注入），
/// Skill 链接到该目录下的 skills，指令集由宿主通过 <c>--append-system-prompt</c> 追加。
/// </summary>
public sealed class GrokBuildPlugin : INimbusPlugin, IAgentProvider, IAgentAdapterProvider,
    IAgentRuntimeInstaller, IAgentRuntimeUpdater
{
    /// <summary>由宿主解析成 ~/.nimbus/agents/grok-build。</summary>
    private const string GrokHome = "{agentHome}";

    private static readonly AgentProfile GrokBuild = new()
    {
        Id = "grok-build",
        DisplayName = "Grok Build",
        Command = "grok",
        Protocol = AgentProtocol.StreamJson,
        AdapterId = GrokCliAdapter.AdapterId,
        HistoryKind = AgentHistoryKind.None,
        HomeEnvironmentVariable = "GROK_HOME",
        DefaultHomeDirectory = "~/.grok",
        DefaultArgs =
        [
            // 无头脚本不检查更新，避免拖慢每次发送
            "--no-auto-update",
            // 与 Claude Code stream-json 相同的 Messages 线格式，宿主可直接复用解析与展示
            "--output-format", "streaming-messages-json",
            "--include-partial-messages",
        ],
        SkillDirectories = [Path.Combine(GrokHome, "skills")],
        SlashCommandDirectory = Path.Combine(GrokHome, "commands"),
        // grok 没有 --mcp-config：MCP 服务器写在 GROK_HOME 的 config.toml 里，
        // 宿主只替换 [mcp_servers] 段，installer / marketplace 等段原样保留。
        McpConfigFile = Path.Combine(GrokHome, "config.toml"),
        McpConfigFormat = McpConfigFormat.Toml,
        SystemPromptArgument = "--append-system-prompt",
        ResumeArgument = "-r",
        ForkArgument = "--fork-session",
        ProjectCommandDirectories = [".grok/commands"],
        ProjectSkillDirectories = [".grok/skills"],
        // grok 不读「网关地址」这类环境变量，适配器会把下面三个值写进 config.toml 的 [model.nimbus]；
        // 宿主内嵌网关按会话注入，用户在设置里填的外部网关优先（设置项同名，覆盖后写入）
        GatewayEnvironment = new Dictionary<string, string>
        {
            // 内嵌网关的 OpenAI 入口在 /m/{key}/v1/chat/completions，base_url 必须带上 /v1
            ["GROK_GATEWAY_BASE_URL"] = "{baseUrl}/v1",
            ["GROK_GATEWAY_API_KEY"] = "{token}",
            ["GROK_GATEWAY_MODEL"] = "{model}",
        },
        Environment = new Dictionary<string, string>
        {
            // 显式打开跨会话记忆；需要关闭时在设置里打开 GROK_NO_MEMORY
            ["GROK_MEMORY"] = "1",
            // 无头模式没有交互式审批：默认跳过确认，用户可在设置里改成 default / plan 等
            ["GROK_PERMISSION_MODE"] = "bypassPermissions",
            ["GROK_MAX_TURNS"] = "50",
        },
        Settings =
        [
            new AgentSettingField
            {
                Key = "XAI_API_KEY",
                Label = "xAI API Key（可选）",
                Kind = AgentSettingKind.Secret,
                Description = "留空则使用 `grok login` 的登录状态；设置后作为 XAI_API_KEY 注入 Grok 进程。",
                Placeholder = "xai-...",
            },
            new AgentSettingField
            {
                Key = "GROK_MODEL",
                Label = "模型 ID",
                Description = "传给 `grok -m` 的模型；留空使用 Grok 的默认模型。",
                Placeholder = "grok-4.5",
            },
            new AgentSettingField
            {
                Key = "GROK_PERMISSION_MODE",
                Label = "权限模式",
                Kind = AgentSettingKind.Choice,
                DefaultValue = "bypassPermissions",
                Description = "bypassPermissions 会自动执行所有工具（等同 --always-approve）；需要逐次确认时改为 default。",
                Options =
                [
                    new AgentSettingOption("default", "默认（按规则询问）"),
                    new AgentSettingOption("acceptEdits", "自动接受编辑"),
                    new AgentSettingOption("auto", "自动判断"),
                    new AgentSettingOption("dontAsk", "不询问（拒绝未允许项）"),
                    new AgentSettingOption("bypassPermissions", "跳过所有确认"),
                    new AgentSettingOption("plan", "计划模式"),
                ],
            },
            new AgentSettingField
            {
                Key = "GROK_EFFORT",
                Label = "推理强度",
                Description = "可选：low / medium / high；留空使用模型默认值。",
                Placeholder = "medium",
            },
            new AgentSettingField
            {
                Key = "GROK_MAX_TURNS",
                Label = "最大自动轮数",
                DefaultValue = "50",
                Description = "单次任务最多执行多少轮模型调用，避免长任务无限消耗。",
            },
            new AgentSettingField
            {
                Key = "GROK_DISABLE_WEB_SEARCH",
                Label = "禁用联网搜索",
                Kind = AgentSettingKind.Bool,
                DefaultValue = "false",
                Description = "打开后传入 --disable-web-search，只使用本地工具。",
            },
            new AgentSettingField
            {
                Key = "GROK_GATEWAY_BASE_URL",
                Label = "模型网关地址（可选）",
                Description =
                    "OpenAI 兼容的 /v1 地址（如 http://127.0.0.1:3425/v1）。填写后写入 grok 的 config.toml，" +
                    "以自定义模型 nimbus 接入；留空则用 grok 自己的账号与模型（宿主的模型网关会自动填充这一项）。",
                Placeholder = "http://127.0.0.1:3425/v1",
            },
            new AgentSettingField
            {
                Key = "GROK_GATEWAY_API_KEY",
                Label = "网关 API Key",
                Kind = AgentSettingKind.Secret,
                Description = "随网关地址一起写入 [model.nimbus] 的 api_key；留空则不写（沿用 grok 的登录态）。",
            },
            new AgentSettingField
            {
                Key = "GROK_GATEWAY_MODEL",
                Label = "网关模型 ID",
                Description = "发给网关的模型名，如 deepseek-v4.1-flash；留空时用「模型 ID」这一项的值。",
                Placeholder = "deepseek-v4.1-flash",
            },
        ],
        CommandDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["compact"] = "压缩对话上下文",
            ["context"] = "查看上下文占用",
            ["session-info"] = "查看当前会话信息",
            ["plugins"] = "管理插件、Hook、Skill 与 MCP",
            ["memory"] = "开关跨会话记忆",
            ["resume"] = "恢复历史会话",
            ["fork"] = "从当前会话分叉",
            ["rewind"] = "回退到之前的某一轮",
            ["model"] = "切换模型",
            ["permissions"] = "查看或调整权限",
            ["status"] = "查看状态",
        },
    };

    public void Activate(IPluginContext context)
    {
        // 无需初始化；所有能力通过下面的扩展点返回
    }

    public IEnumerable<AgentProfile> GetAgents() => [GrokBuild];

    public IEnumerable<IAgentAdapterFactory> GetAdapterFactories() => [new GrokCliAdapterFactory()];

    public bool Handles(AgentProfile agent) =>
        string.Equals(agent.Id, GrokBuild.Id, StringComparison.OrdinalIgnoreCase);

    public string DescribeInstall(AgentProfile agent) => new GrokRuntimeInstaller().DescribeInstall(agent);

    public Task<AgentRuntimeInstallResult> InstallAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        new GrokRuntimeInstaller().InstallAsync(agent, progress, cancellationToken);

    // ── IAgentRuntimeUpdater：用官方 grok update --check 判断是否有新版本 ──
    public Task<AgentRuntimeUpdate?> CheckAsync(AgentProfile agent, CancellationToken cancellationToken = default) =>
        new GrokRuntimeUpdater().CheckAsync(agent, cancellationToken);

    public Task<AgentRuntimeInstallResult> UpdateAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        new GrokRuntimeUpdater().UpdateAsync(agent, progress, cancellationToken);
}
