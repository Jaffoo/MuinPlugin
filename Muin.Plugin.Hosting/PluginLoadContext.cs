using System.Reflection;
using System.Runtime.Loader;

namespace Muin.Plugin.Hosting;

/// <summary>
/// 插件专用程序集加载上下文。
/// 每个插件程序集使用独立的可回收上下文，卸载时调用
/// <see cref="AssemblyLoadContext.Unload"/> 释放程序集文件占用，支持热更新。
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
  // 宿主与插件必须共享同一个 IPlugin 定义，否则接口类型不通用、无法转换
  private static readonly string HostAssemblyName =
    typeof(IPlugin).Assembly.GetName().Name ?? "Muin.Plugin.Hosting";

  private readonly AssemblyDependencyResolver? _resolver;
  private readonly string? _dependencePath;

  /// <summary>
  /// 插件程序集绝对路径
  /// </summary>
  public string AssemblyPath { get; }

  public PluginLoadContext(string assemblyPath, string? dependencePath = null)
    : base($"Plugin::{Path.GetFileNameWithoutExtension(assemblyPath)}", isCollectible: true)
  {
    AssemblyPath = assemblyPath;
    _dependencePath = dependencePath;

    try
    {
      _resolver = new AssemblyDependencyResolver(assemblyPath);
    }
    catch
    {
      // 插件没有 .deps.json 时无法构造解析器，退回到依赖目录 / 默认上下文
      _resolver = null;
    }
  }

  protected override Assembly? Load(AssemblyName assemblyName)
  {
    var name = assemblyName.Name;
    if (string.IsNullOrEmpty(name)) return null;

    // 宿主程序集和 .NET 运行时程序集一律交回默认上下文，保证类型统一
    if (string.Equals(name, HostAssemblyName, StringComparison.OrdinalIgnoreCase))
      return null;

    // 第三方 DLL 统一放在 DependencePath，优先从此处加载
    if (!string.IsNullOrWhiteSpace(_dependencePath))
    {
      var external = Path.Combine(_dependencePath, name + ".dll");
      if (File.Exists(external))
        return LoadFromAssemblyPath(external);
    }

    // 再用插件自带的 .deps.json 解析（插件同目录下的依赖）
    var resolved = _resolver?.ResolveAssemblyToPath(assemblyName);
    return resolved is null ? null : LoadFromAssemblyPath(resolved);
  }

  protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
  {
    var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
    return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
  }
}
