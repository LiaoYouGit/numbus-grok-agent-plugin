using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Nimbus.Plugins.Abstractions;

namespace Nimbus.Plugin.GrokBuild;

/// <summary>
/// Grok Build 的运行时更新检查：直接使用官方 CLI 自带的
/// <c>grok update --check --json</c>（返回 currentVersion / latestVersion / updateAvailable），
/// 更新用 <c>grok update</c>。
/// </summary>
public sealed class GrokRuntimeUpdater : IAgentRuntimeUpdater
{
    public bool Handles(AgentProfile agent) =>
        string.Equals(agent.Id, "grok-build", StringComparison.OrdinalIgnoreCase);

    public async Task<AgentRuntimeUpdate?> CheckAsync(AgentProfile agent, CancellationToken cancellationToken = default)
    {
        var executable = agent.ExecutablePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return null;
        }

        var result = await RunAsync(executable, ["update", "--check", "--json"], null, cancellationToken)
            .ConfigureAwait(false);
        if (result is null || result.ExitCode != 0)
        {
            return null;
        }

        var json = ExtractJson(result.Output);
        if (json is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var current = TryString(root, "currentVersion") ?? NormalizeVersion(agent.Version);
            var latest = TryString(root, "latestVersion");
            if (string.IsNullOrWhiteSpace(latest))
            {
                return null;
            }

            var available = root.TryGetProperty("updateAvailable", out var flag) && flag.GetBoolean();
            return new AgentRuntimeUpdate(agent.Id, current, latest, available, "grok-cli");
        }
        catch
        {
            return null;
        }
    }

    public async Task<AgentRuntimeInstallResult> UpdateAsync(
        AgentProfile agent,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var executable = agent.ExecutablePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return AgentRuntimeInstallResult.Fail("没有找到 grok 可执行文件，请先重新探测或安装 Grok Build。");
        }

        progress?.Report($"执行：{Path.GetFileName(executable)} update");

        var result = await RunAsync(executable, ["update"], progress, cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            return AgentRuntimeInstallResult.Fail("启动 grok update 失败。");
        }

        if (result.ExitCode != 0)
        {
            var first = result.Output.Split('\n').FirstOrDefault()?.Trim();
            return AgentRuntimeInstallResult.Fail(
                $"grok update 退出码 {result.ExitCode}" + (string.IsNullOrWhiteSpace(first) ? "。" : $"：{first}"));
        }

        var last = result.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();

        return AgentRuntimeInstallResult.Ok(
            string.IsNullOrWhiteSpace(last) ? "Grok Build 已更新到最新版本。" : last);
    }

    private static async Task<ProcessResult?> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };
            var output = new StringBuilder();

            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    output.AppendLine(e.Data);
                    progress?.Report(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    output.AppendLine(e.Data);
                    progress?.Report(e.Data);
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 超时/取消时结束子进程，避免留下孤儿 grok 进程
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 已经退出
                }

                throw;
            }

            return new ProcessResult(process.ExitCode, output.ToString().Trim());
        }
        catch
        {
            return null;
        }
    }

    private static string? TryString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>命令行可能先输出进度行，取最后一行以 { 开头的 JSON。</summary>
    private static string? ExtractJson(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Reverse())
        {
            var candidate = line.StartsWith('﻿') ? line[1..] : line;
            if (candidate.StartsWith('{'))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim();
        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }

    private sealed record ProcessResult(int ExitCode, string Output);
}
