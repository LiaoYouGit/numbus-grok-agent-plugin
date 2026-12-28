namespace Nimbus.Plugins.Abstractions;

/// <summary>
/// Agent 的对话历史会话：由提供该 Agent 的插件解析并返回，宿主只负责展示与续接。
/// </summary>
public sealed class AgentHistorySession
{
    public required string Id { get; init; }

    /// <summary>历史记录文件（插件自己知道格式，宿主只把它当作不透明路径回传给插件）。</summary>
    public required string FilePath { get; init; }

    public required string WorkingDirectory { get; init; }

    public required string Title { get; init; }

    /// <summary>历史来源标识：插件提供时通常等于 Agent id；Nimbus 自有记录为 “nimbus”。</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>Title 是否来自历史内容；false 表示只是占位名。</summary>
    public bool HasTitle { get; init; }

    public DateTime UpdatedAt { get; init; }
}

public enum AgentTranscriptRole
{
    User,
    Assistant,
}

/// <summary>用于回放到消息区的一条历史记录。</summary>
public sealed class AgentTranscriptEntry
{
    public required AgentTranscriptRole Role { get; init; }

    public string Text { get; init; } = string.Empty;

    /// <summary>该条 assistant 记录里调用的工具。</summary>
    public IReadOnlyList<AgentToolCall> Tools { get; init; } = [];
}

/// <summary>历史记录中一次工具调用（名称、参数摘要与原始参数）。</summary>
public sealed class AgentToolCall
{
    public required string Name { get; init; }

    public string Summary { get; init; } = string.Empty;

    /// <summary>工具参数原始 JSON；用于从历史记录还原文件改动。</summary>
    public string InputJson { get; init; } = string.Empty;
}

/// <summary>
/// 历史扩展点：插件为自己的 Agent 提供历史扫描、读取与续接能力。
/// 宿主不再内置任何 Agent 的历史格式；没有插件提供时，该 Agent 不读取外部历史。
/// </summary>
public interface IAgentHistoryProvider
{
    /// <summary>该 provider 是否负责这个 Agent（通常按 <see cref="AgentProfile.Id"/> 判断）。</summary>
    bool Handles(AgentProfile agent);

    /// <summary>扫描全部历史会话（按更新时间倒序由调用方决定）。</summary>
    IReadOnlyList<AgentHistorySession> Scan();

    AgentHistorySession? FindById(string sessionId);

    /// <summary>按「工作目录 + 创建时间 + 标题」反查可续接的会话；实现可忽略不支持的参数。</summary>
    AgentHistorySession? FindResumable(
        string workingDirectory,
        DateTimeOffset createdAfter,
        string? expectedTitle,
        IReadOnlySet<string>? excludeIds = null);

    /// <summary>读取一条历史记录，用于界面回放。</summary>
    IReadOnlyList<AgentTranscriptEntry> ReadMessages(string transcriptPath);

    /// <summary>按工作目录与会话 Id 定位历史文件；插件不支持迁移时返回 null。</summary>
    string? GetTranscriptPath(string workingDirectory, string sessionId);

    /// <summary>把历史迁移到新工作目录，返回新文件路径；不支持时返回 null。</summary>
    string? MigrateSession(string sessionId, string sourcePath, string targetDirectory);
}

/// <summary>
/// 历史导入扩展点（可选）：把 Agent 旧配置目录里的会话复制到当前配置目录，
/// 让 CLI 的 --resume 能按会话 Id 找到它（只复制，不删除源文件）。
/// 宿主把 Agent 配置目录搬到 Nimbus 数据目录后，旧目录的历史仍可浏览，
/// 但 CLI 只在新目录里查找会话；不导入的话续接旧会话会报「找不到会话」。
/// </summary>
public interface IAgentHistoryImporter
{
    /// <summary>把会话导入当前配置目录；返回导入后的文件路径，无法导入时返回 null。</summary>
    string? ImportSession(string sessionId, string sourcePath, string workingDirectory);
}

/// <summary>
/// 历史删除扩展点（可选）：插件知道自己的历史还牵涉哪些文件/索引，
/// 由它决定删除哪些内容。没有实现时宿主只删除 <see cref="AgentHistorySession.FilePath"/> 指向的文件。
/// </summary>
public interface IAgentHistoryMaintenance
{
    /// <summary>删除一条历史会话及其相关文件；返回是否删除成功。</summary>
    bool Delete(AgentHistorySession session);
}
