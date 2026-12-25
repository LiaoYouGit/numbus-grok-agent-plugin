namespace Nimbus.Plugins.Abstractions;

/// <summary>插件可申请的权限。</summary>
[Flags]
public enum PluginPermissions
{
    None = 0,
    FileSystem = 1,
    Network = 2,
    Process = 4,
}

/// <summary>插件 manifest.json 的映射模型。</summary>
public sealed record PluginManifest
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>相对插件目录的入口程序集文件名。</summary>
    public required string EntryAssembly { get; init; }

    /// <summary>兼容的最低 Nimbus 版本。</summary>
    public string MinHostVersion { get; init; } = "0.1.0";

    /// <summary>一句话描述，显示在插件卡片上。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>插件分类（如「编程」「工具」），插件市场的标签用它分组。</summary>
    public string Category { get; init; } = "其他";

    /// <summary>
    /// 插件声明的能力类型：agent / skill / mcp（可多选）。
    /// 只用于安装前展示与卡片标签；实际能力以插件实现的扩展点接口为准。
    /// </summary>
    public IReadOnlyList<string> Provides { get; init; } = [];

    public PluginPermissions Permissions { get; init; } = PluginPermissions.None;

    /// <summary>
    /// 插件已弃用：仍可运行，但插件中心会显示「已弃用」徽标，宿主也不再把它作为默认选择。
    /// </summary>
    public bool Deprecated { get; init; }

    /// <summary>替代插件 Id（弃用时显示在徽标提示里），可为空。</summary>
    public string? ReplacedBy { get; init; }
}
