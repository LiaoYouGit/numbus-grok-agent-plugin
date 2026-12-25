# Grok Build Agent

把 xAI 官方 [Grok Build CLI](https://x.ai/cli) 接入 Nimbus 的插件。

## 安装

在 Nimbus 的插件中心 → 安装插件 → Git 仓库，填入：

```
https://github.com/LiaoYouGit/numbus-grok-agent-plugin
```

安装后插件会出现在 Agent 列表；未检测到 `grok` 时可用卡片上的「安装」按钮走官方安装脚本。

## 仓库结构

```
nimbus-plugin.json              插件清单（宿主据此识别入口程序集）
Nimbus.Plugin.GrokBuild.dll     入口程序集（安装时整包复制，必须位于根目录）
plugin/                         插件源码与工程文件
contracts/Nimbus.Plugins.Abstractions/  插件契约（与宿主共享，不随包分发）
build.ps1                       构建并刷新根目录二进制
```

## 构建

```powershell
dotnet build plugin/Nimbus.Plugin.GrokBuild.csproj -c Release
# 或：pwsh ./build.ps1   （顺带把 DLL 与 deps.json 复制到仓库根目录）
```

契约工程 `contracts/Nimbus.Plugins.Abstractions` 是 Nimbus 宿主契约的副本，
升级 Nimbus 后如契约有变化，需要同步更新该目录再重新构建。

## 能力

- **官方安装器**：Windows 使用 `irm https://x.ai/cli/install.ps1 | iex`，macOS/Linux 使用 `curl -fsSL https://x.ai/cli/install.sh | bash`。
- **流式对话**：`grok --output-format streaming-messages-json --include-partial-messages`，与 Claude Code 相同的 Messages 线格式，Nimbus 直接复用消息、工具与用量展示。
- **会话续接**：每轮一个 `grok` 进程，通过 `-r <session-id>` 接续；分叉使用 `--fork-session`。
- **统一目录**：`GROK_HOME=~/.nimbus/agents/grok-build`，首次使用会把 `~/.grok` 的配置复制过来（不迁移 `projects/` 等大目录，旧目录保持不变）。
- **统一指令集**：`~/.nimbus/instructions/global.md` 与 `~/.nimbus/instructions/grok-build.md` 会自动追加到系统提示。
- **记忆**：默认注入 `GROK_MEMORY=1`；需要关闭时在设置里打开「禁用记忆」对应的环境变量（`GROK_NO_MEMORY`）。
- **Skill**：Nimbus 安装的 Skill 会链接到 `~/.nimbus/agents/grok-build/skills`。

## 设置项

| 键 | 说明 |
| --- | --- |
| `XAI_API_KEY` | 可选；留空使用 `grok login` 的登录状态 |
| `GROK_MODEL` | `-m` 模型 ID，留空用默认模型 |
| `GROK_PERMISSION_MODE` | 默认 `bypassPermissions`，可改为 `default` / `plan` 等 |
| `GROK_EFFORT` | 推理强度 |
| `GROK_MAX_TURNS` | 单次任务最大轮数 |
| `GROK_DISABLE_WEB_SEARCH` | 禁用联网搜索 |

## 已知限制

- 暂未把 Nimbus 的模型网关与 MCP 配置注入 Grok（下一阶段：写 `config.toml` 的 `[model.*]` / `[mcp_servers]`）。
- 旧 `~/.grok` 的会话历史不迁移；需要时可在 Grok 里用 `grok import` 或继续使用原目录。
