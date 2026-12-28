using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Nimbus.Plugins.Abstractions;

namespace Nimbus.Plugin.GrokBuild;

/// <summary>适配器工厂：把 grok-cli 注册进宿主的适配器注册表。</summary>
public sealed class GrokCliAdapterFactory : IAgentAdapterFactory
{
    public string Id => GrokCliAdapter.AdapterId;

    public bool CanHandle(AgentProfile agent) =>
        string.Equals(agent.AdapterId, Id, StringComparison.OrdinalIgnoreCase);

    public IAgentAdapter Create(IAgentSession session) => new GrokCliAdapter(session);
}

/// <summary>
/// Grok Build CLI 适配器：<c>grok -p &lt;prompt&gt; --output-format streaming-messages-json</c>。
/// 输出采用 Anthropic Messages 的 stream-json 线格式，宿主可以直接复用
/// Claude Code 的消息、工具与用量展示；CLI 是「一轮一个进程」，
/// 多轮通过 <c>-r &lt;session-id&gt;</c> 接续，因此每次发送用信号量串行化。
/// </summary>
public sealed class GrokCliAdapter : IAgentAdapter
{
    public const string AdapterId = "grok-cli";

    /// <summary>网关模型在 grok 配置里的段名与模型 ID：<c>[model.nimbus]</c>。</summary>
    private const string GatewayModelName = "nimbus";

    private static readonly string[] ChatIdKeys =
        ["session_id", "sessionId", "chatId", "chat_id", "conversationId", "conversation_id"];

    private readonly IAgentSession _session;
    private readonly Channel<AgentEvent> _channel = Channel.CreateUnbounded<AgentEvent>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly SemaphoreSlim _turnGate = new(1, 1);
    private readonly StringBuilder _stderrTail = new();
    private Process? _currentProcess;
    private string? _chatId;
    private bool _interrupted;
    private bool _disposed;

    public GrokCliAdapter(IAgentSession session)
    {
        _session = session;
        Session = session;
        _chatId = session.ResumeSessionId;
    }

    public IAgentSession Session { get; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        // Grok 没有常驻进程；恢复会话时先告诉外壳已有的 session id
        if (!string.IsNullOrEmpty(_chatId))
        {
            Publish(new JsonObject
            {
                ["type"] = "system",
                ["subtype"] = "init",
                ["session_id"] = _chatId,
            }.ToJsonString());
        }

        return Task.CompletedTask;
    }

    public async Task SendAsync(
        string text,
        IReadOnlyList<AgentImage> images,
        CancellationToken cancellationToken = default)
    {
        await _turnGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunTurnAsync(text, images, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    private async Task RunTurnAsync(
        string text,
        IReadOnlyList<AgentImage> images,
        CancellationToken cancellationToken)
    {
        var executable = _session.Agent.ExecutablePath
            ?? throw new InvalidOperationException(
                $"未探测到 Agent「{_session.Agent.DisplayName}」，请先安装或重新探测。");

        _interrupted = false;

        // grok 只认 config.toml 里的模型定义：每轮启动前把网关模型写进去
        var useGatewayModel = ApplyGatewayModelConfig();

        var arguments = new List<string>(_session.Agent.DefaultArgs);
        arguments.AddRange(_session.ExtraArguments);

        if (!string.IsNullOrEmpty(_chatId))
        {
            arguments.Add("-r");
            arguments.Add(_chatId);
        }

        if (!string.IsNullOrWhiteSpace(_session.WorkingDirectory))
        {
            arguments.Add("--cwd");
            arguments.Add(_session.WorkingDirectory);
        }

        if (useGatewayModel)
        {
            // 网关模型在 config.toml 里叫 nimbus，命令行 -m 必须指到同一个名字
            arguments.Add("-m");
            arguments.Add(GatewayModelName);
        }
        else
        {
            AddIfSet(arguments, "GROK_MODEL", "-m");
        }

        AddIfSet(arguments, "GROK_EFFORT", "--reasoning-effort");
        AddIfSet(arguments, "GROK_MAX_TURNS", "--max-turns");
        AddIfSet(arguments, "GROK_PERMISSION_MODE", "--permission-mode");
        AddFlag(arguments, "GROK_ALWAYS_APPROVE", "--always-approve");
        AddFlag(arguments, "GROK_NO_MEMORY", "--no-memory");
        AddFlag(arguments, "GROK_DISABLE_WEB_SEARCH", "--disable-web-search");

        if (images.Count > 0)
        {
            arguments.Add("--prompt-json");
            arguments.Add(BuildPromptJson(text, images));
        }
        else
        {
            arguments.Add("--single");
            arguments.Add(text);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(_session.WorkingDirectory))
        {
            startInfo.WorkingDirectory = _session.WorkingDirectory;
        }

        foreach (var (name, value) in _session.EnvironmentVariables)
        {
            startInfo.Environment[name] = value;
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 Grok 进程。");

        _currentProcess = process;

        var sawResult = false;
        var stdoutTask = Task.Run(
            () => PumpStdoutAsync(process, () => sawResult = true, cancellationToken),
            cancellationToken);
        var stderrTask = PumpStderrAsync(process, cancellationToken);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await stdoutTask.ConfigureAwait(false);
        await stderrTask.ConfigureAwait(false);
        _currentProcess = null;

        if (!sawResult)
        {
            Publish(BuildTerminalResult(process.ExitCode));
        }
    }

    /// <summary>
    /// grok 没有「网关地址」这类启动参数：模型只能来自 <c>config.toml</c> 的 <c>[model.*]</c>。
    /// 每轮启动前把 <c>GROK_GATEWAY_BASE_URL</c> / <c>_API_KEY</c> / <c>_MODEL</c> 写成
    /// <c>[model.nimbus]</c> 并把默认模型指向它；没配网关时移除 Nimbus 写过的这两段。
    /// 返回是否启用了网关模型（决定命令行 <c>-m</c> 用哪个名字）。
    /// </summary>
    private bool ApplyGatewayModelConfig()
    {
        try
        {
            if (!_session.EnvironmentVariables.TryGetValue("GROK_HOME", out var home) ||
                string.IsNullOrWhiteSpace(home))
            {
                return false;
            }

            var path = Path.Combine(home.Trim(), "config.toml");
            var baseUrl = ReadEnvironment("GROK_GATEWAY_BASE_URL");
            var modelSection = $"model.{GatewayModelName}";

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                // 只清理 Nimbus 自己写过的段，用户手写的 [models] 不动
                if (File.Exists(path) &&
                    File.ReadAllText(path).Contains($"[{modelSection}]", StringComparison.OrdinalIgnoreCase))
                {
                    TomlSectionWriter.Write(path, ["models", modelSection], []);
                }

                return false;
            }

            var model = ReadEnvironment("GROK_GATEWAY_MODEL") ?? ReadEnvironment("GROK_MODEL");
            if (string.IsNullOrWhiteSpace(model))
            {
                // 不知道上游模型名时不写，避免把请求发成 models=null
                return false;
            }

            var body = new StringBuilder();
            body.Append("model = ").Append(TomlSectionWriter.Quote(model)).AppendLine();
            body.Append("base_url = ").Append(TomlSectionWriter.Quote(baseUrl.TrimEnd('/'))).AppendLine();

            var apiKey = ReadEnvironment("GROK_GATEWAY_API_KEY");
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                body.Append("api_key = ").Append(TomlSectionWriter.Quote(apiKey)).AppendLine();
            }

            body.Append("name = ").Append(TomlSectionWriter.Quote($"Nimbus · {model}")).AppendLine();

            TomlSectionWriter.Write(
                path,
                ["models", modelSection],
                [
                    new TomlSection("models", $"default = {TomlSectionWriter.Quote(GatewayModelName)}"),
                    new TomlSection(modelSection, body.ToString()),
                ]);

            return true;
        }
        catch
        {
            // 配置文件写不进去时照常启动，用 grok 自己的模型
            return false;
        }
    }

    private string? ReadEnvironment(string key) =>
        _session.EnvironmentVariables.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private void AddIfSet(List<string> arguments, string environmentKey, string argument)
    {
        if (_session.EnvironmentVariables.TryGetValue(environmentKey, out var value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            arguments.Add(argument);
            arguments.Add(value.Trim());
        }
    }

    private void AddFlag(List<string> arguments, string environmentKey, string argument)
    {
        if (_session.EnvironmentVariables.TryGetValue(environmentKey, out var value) &&
            value is not null &&
            (value.Equals("1", StringComparison.OrdinalIgnoreCase) ||
             value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
             value.Equals("yes", StringComparison.OrdinalIgnoreCase)))
        {
            arguments.Add(argument);
        }
    }

    /// <summary>把文本与图片组装成 Messages API 内容块数组。</summary>
    private static string BuildPromptJson(string text, IReadOnlyList<AgentImage> images)
    {
        var blocks = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        foreach (var image in images)
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = image.MediaType,
                    ["data"] = Convert.ToBase64String(image.Data),
                },
            });
        }

        return blocks.ToJsonString();
    }

    private async Task PumpStdoutAsync(Process process, Action markResult, CancellationToken cancellationToken)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var (type, payload) = Normalize(line);
                if (string.Equals(type, "result", StringComparison.OrdinalIgnoreCase))
                {
                    markResult();
                }

                if (type.Length > 0)
                {
                    _channel.Writer.TryWrite(new AgentEvent(type, payload));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消
        }
        catch (Exception ex)
        {
            _channel.Writer.TryWrite(new AgentEvent("stderr", $"读取 Grok 输出失败：{ex.Message}"));
        }
    }

    private async Task PumpStderrAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                lock (_stderrTail)
                {
                    if (_stderrTail.Length > 16 * 1024)
                    {
                        _stderrTail.Clear();
                    }

                    _stderrTail.AppendLine(line);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消
        }
    }

    /// <summary>把 Grok 的 JSON 行转成外壳认识的事件；必要时补上统一的 session_id。</summary>
    private (string Type, string Payload) Normalize(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject node)
            {
                return ("stderr", line);
            }

            foreach (var key in ChatIdKeys)
            {
                if (node[key] is JsonValue value &&
                    value.TryGetValue<string>(out var id) &&
                    !string.IsNullOrWhiteSpace(id))
                {
                    _chatId = id;
                    break;
                }
            }

            var sessionId = _chatId ?? _session.ResumeSessionId;
            if (!node.ContainsKey("session_id") && !string.IsNullOrEmpty(sessionId))
            {
                node["session_id"] = sessionId;
            }

            var type = node["type"] is JsonValue typeValue &&
                       typeValue.TryGetValue<string>(out var typeText)
                ? typeText
                : "raw";

            return (type, node.ToJsonString());
        }
        catch (JsonException)
        {
            return ("stderr", line);
        }
    }

    private string BuildTerminalResult(int exitCode)
    {
        if (_interrupted)
        {
            return new JsonObject
            {
                ["type"] = "result",
                ["subtype"] = "error",
                ["is_error"] = true,
                ["result"] = "已打断",
                ["session_id"] = _chatId ?? _session.ResumeSessionId,
            }.ToJsonString();
        }

        if (exitCode == 0)
        {
            return new JsonObject
            {
                ["type"] = "result",
                ["subtype"] = "success",
                ["session_id"] = _chatId ?? _session.ResumeSessionId,
            }.ToJsonString();
        }

        string stderr;
        lock (_stderrTail)
        {
            stderr = _stderrTail.ToString().Trim();
        }

        return new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "error",
            ["is_error"] = true,
            ["result"] = string.IsNullOrWhiteSpace(stderr)
                ? $"Grok 退出码 {exitCode}。"
                : $"Grok 退出码 {exitCode}：{stderr}",
            ["session_id"] = _chatId ?? _session.ResumeSessionId,
        }.ToJsonString();
    }

    private void Publish(string payload)
    {
        var type = "raw";
        try
        {
            if (JsonNode.Parse(payload) is JsonObject node &&
                node["type"] is JsonValue value &&
                value.TryGetValue<string>(out var text))
            {
                type = text;
            }
        }
        catch (JsonException)
        {
            // 保持 raw
        }

        _channel.Writer.TryWrite(new AgentEvent(type, payload));
    }

    public Task InterruptAsync(CancellationToken cancellationToken = default)
    {
        _interrupted = true;
        var process = _currentProcess;
        if (process is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 进程可能刚好退出
        }

        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<AgentEvent> ReadEventsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var evt in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    public Task StopAsync()
    {
        _interrupted = true;
        try
        {
            _currentProcess?.Kill(entireProcessTree: true);
        }
        catch
        {
            // 忽略
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _ = StopAsync();
        _channel.Writer.TryComplete();
        _turnGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
