namespace Nimbus.Plugins.Abstractions;

/// <summary>Agent 运行时（CLI）的安装结果。</summary>
public sealed record AgentRuntimeInstallResult(bool Success, string Message)
{
    public static AgentRuntimeInstallResult Ok(string message) => new(true, message);

    public static AgentRuntimeInstallResult Fail(string message) => new(false, message);
}

/// <summary>
/// 运行时安装扩展点：插件说明并安装自己 Agent 依赖的 CLI。
/// 宿主只在用户确认后调用，自身不内置任何 Agent 的安装命令或包名。
/// </summary>
public interface IAgentRuntimeInstaller
{
    /// <summary>该安装器是否负责这个 Agent。</summary>
    bool Handles(AgentProfile agent);

    /// <summary>给用户看的安装说明：前置条件与将要执行的命令。</summary>
    string DescribeInstall(AgentProfile agent);

    /// <summary>执行安装；progress 逐行回传命令行输出，供宿主展示进度。</summary>
    Task<AgentRuntimeInstallResult> InstallAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Agent 运行时（CLI）的版本检查结果。</summary>
public sealed record AgentRuntimeUpdate(
    string AgentId,
    string? CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string? Source = null)
{
    /// <summary>已是最新（或无法判断是否有更新）。</summary>
    public static AgentRuntimeUpdate UpToDate(string agentId, string? current, string? source = null) =>
        new(agentId, current, current, false, source);
}

/// <summary>
/// 运行时更新扩展点：插件知道自己的 CLI 从哪里装、怎么检查新版本，
/// 宿主只负责定时调用、缓存结果与提示用户。
/// 与 <see cref="IAgentRuntimeInstaller"/> 分开，是因为并非每个插件都支持更新检查。
/// </summary>
public interface IAgentRuntimeUpdater
{
    /// <summary>该更新器是否负责这个 Agent。</summary>
    bool Handles(AgentProfile agent);

    /// <summary>
    /// 检查是否有新版本；返回 null 表示当前无法检查（离线、CLI 不支持等），宿主不会因此在界面上提示。
    /// 实现方应自行处理超时与异常，不要抛出。
    /// </summary>
    Task<AgentRuntimeUpdate?> CheckAsync(AgentProfile agent, CancellationToken cancellationToken = default);

    /// <summary>执行更新（官方 update 命令 / 包管理器）；progress 逐行回传命令行输出。</summary>
    Task<AgentRuntimeInstallResult> UpdateAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}
