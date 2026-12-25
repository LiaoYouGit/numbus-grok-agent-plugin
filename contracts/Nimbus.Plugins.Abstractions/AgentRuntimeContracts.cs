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
