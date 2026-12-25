using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Nimbus.Plugins.Abstractions;

namespace Nimbus.Plugin.GrokBuild;

/// <summary>
/// Grok Build CLI 的官方安装器：Windows 使用 PowerShell 脚本，macOS/Linux 使用 shell 脚本。
/// 安装完成后把 <c>~/.grok/bin</c> 补进当前进程 PATH，宿主无需重启即可重新探测。
/// </summary>
public sealed class GrokRuntimeInstaller : IAgentRuntimeInstaller
{
    private const string InstallScriptUrl = "https://x.ai/cli/install.ps1";
    private const string InstallScriptUrlUnix = "https://x.ai/cli/install.sh";

    public bool Handles(AgentProfile agent) =>
        string.Equals(agent.Id, "grok-build", StringComparison.OrdinalIgnoreCase);

    public string DescribeInstall(AgentProfile agent) =>
        $"将使用 xAI 官方安装脚本安装 {agent.DisplayName}。\n" +
        (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"命令：irm {InstallScriptUrl} | iex"
            : $"命令：curl -fsSL {InstallScriptUrlUnix} | bash") +
        "\n安装完成后会自动重新探测 Agent；也可以从 https://x.ai/cli 手动安装。";

    public async Task<AgentRuntimeInstallResult> InstallAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        ProcessStartInfo start;

        if (isWindows)
        {
            var powershell = FindOnPath("powershell.exe") ?? FindOnPath("pwsh.exe");
            if (powershell is null)
            {
                return AgentRuntimeInstallResult.Fail(
                    "没有找到 PowerShell，无法自动安装。\n\n" +
                    $"请从 https://x.ai/cli 手动安装，或执行：irm {InstallScriptUrl} | iex");
            }

            progress?.Report("正在通过官方安装脚本安装 Grok Build…");
            start = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"irm {InstallScriptUrl} | iex");
        }
        else
        {
            var shell = File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";
            progress?.Report("正在通过官方安装脚本安装 Grok Build…");
            start = new ProcessStartInfo(shell)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-lc");
            start.ArgumentList.Add($"curl -fsSL {InstallScriptUrlUnix} | bash");
        }

        using var process = new Process { StartInfo = start };
        var tail = new Queue<string>();

        void Collect(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            var text = line.Trim();
            lock (tail)
            {
                tail.Enqueue(text);
                while (tail.Count > 20)
                {
                    tail.Dequeue();
                }
            }

            progress?.Report(text);
        }

        process.OutputDataReceived += (_, args) => Collect(args.Data);
        process.ErrorDataReceived += (_, args) => Collect(args.Data);

        try
        {
            if (!process.Start())
            {
                return AgentRuntimeInstallResult.Fail("无法启动安装进程。");
            }
        }
        catch (Exception ex)
        {
            return AgentRuntimeInstallResult.Fail($"无法启动安装进程：{ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已经退出
            }

            return AgentRuntimeInstallResult.Fail("安装已取消。");
        }

        if (process.ExitCode != 0)
        {
            string detail;
            lock (tail)
            {
                detail = string.Join("\n", tail);
            }

            return AgentRuntimeInstallResult.Fail(
                $"安装失败（退出码 {process.ExitCode}）：\n{detail}\n\n" +
                $"也可以手动安装：{(isWindows ? $"irm {InstallScriptUrl} | iex" : $"curl -fsSL {InstallScriptUrlUnix} | bash")}");
        }

        EnsureOnProcessPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".grok",
            "bin"));

        return AgentRuntimeInstallResult.Ok($"{agent.DisplayName} 已安装完成。");
    }

    private static void EnsureOnProcessPath(string directory)
    {
        var current = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var entries = current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Any(entry => string.Equals(entry.TrimEnd('\\', '/'), directory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Environment.SetEnvironmentVariable("PATH", directory + Path.PathSeparator + current);
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // 非法的 PATH 项直接跳过
            }
        }

        return null;
    }
}
