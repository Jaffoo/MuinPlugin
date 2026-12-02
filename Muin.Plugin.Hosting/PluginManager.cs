using System.Reflection;

namespace Muin.Plugin.Hosting;

/// <summary>
/// 宿主侧的插件管理器
/// </summary>
public sealed class PluginManager : IAsyncDisposable
{
  private readonly PluginConfig _config;

  // 保护插件集合与 ALC 映射，避免执行过程中加载/卸载导致集合被修改
  private readonly object _sync = new();
  private readonly List<IPlugin> _plugins = [];
  private readonly Dictionary<IPlugin, PluginLoadContext> _contexts =
    new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// 当前已加载的插件数量
  /// </summary>
  public int Count { get { lock (_sync) return _plugins.Count; } }

  /// <summary>
  /// 当前已加载的插件（返回快照，可安全遍历）
  /// </summary>
  public IReadOnlyList<IPlugin> Plugins
  {
    get { lock (_sync) return [.. _plugins]; }
  }

  /// <summary>
  /// 初始化插件管理器
  /// </summary>
  public PluginManager(string pluginPath = "", string configPath = "", string logPath = "", string dependencePath = "")
  {
    if (string.IsNullOrWhiteSpace(pluginPath)) pluginPath = Path.Combine(AppContext.BaseDirectory, "Plugins");
    if (string.IsNullOrWhiteSpace(dependencePath)) dependencePath = Path.Combine(AppContext.BaseDirectory, "Plugins/Dependences");
    if (string.IsNullOrWhiteSpace(configPath)) configPath = Path.Combine(AppContext.BaseDirectory, "Plugins/Configs");
    if (string.IsNullOrWhiteSpace(logPath)) logPath = Path.Combine(AppContext.BaseDirectory, "Plugins/Logs");
    _config = new()
    {
      PluginPath = pluginPath,
      DependencePath = dependencePath,
      ConfigPath = configPath,
      LogPath = logPath
    };
  }

  /// <summary>
  /// 加载插件目录下的全部插件
  /// </summary>
  public void Load()
  {
    foreach (var dll in EnumeratePluginFiles())
    {
      var result = LoadAssembly(dll);
      if (result is null) continue;

      var added = 0;
      foreach (var plugin in result.Plugins)
        if (AddPlugin(plugin, result.Context)) added++;

      // 全部因 Key 冲突被跳过时，释放刚创建的上下文，避免占用 DLL 文件
      if (added == 0)
        TryUnloadContext(result.Context);
    }
  }

  /// <summary>
  /// 加载指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Load(string key)
  {
    if (string.IsNullOrWhiteSpace(key)) return;
    lock (_sync)
      if (_plugins.Any(p => p.Key == key)) return;

    foreach (var dll in EnumeratePluginFiles())
    {
      var result = LoadAssembly(dll);
      if (result is null) continue;

      var matched = false;
      foreach (var plugin in result.Plugins)
      {
        if (!string.Equals(plugin.Key, key, StringComparison.Ordinal)) continue;
        if (AddPlugin(plugin, result.Context)) matched = true;
      }

      if (!matched)
      {
        TryUnloadContext(result.Context);
        continue;
      }

      return;
    }
  }

  /// <summary>
  /// 加载指定插件
  /// </summary>
  /// <param name="keys">插件唯一标识</param>
  public void Load(List<string> keys)
  {
    ArgumentNullException.ThrowIfNull(keys);
    foreach (var key in keys) Load(key);
  }

  /// <summary>
  /// 禁用所有插件
  /// </summary>
  public void Stop()
  {
    PluginLoadContext[] contexts;
    lock (_sync)
    {
      contexts = [.. _contexts.Values.Distinct()];
      _contexts.Clear();
      _plugins.Clear();
    }

    foreach (var context in contexts)
      TryUnloadContext(context);
  }

  /// <summary>
  /// 禁用指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Stop(string key)
  {
    IPlugin[] targets;
    lock (_sync)
      targets = [.. _plugins.Where(p => p.Key == key)];

    foreach (var plugin in targets)
      RemovePlugin(plugin);
  }

  /// <summary>
  /// 禁用指定插件
  /// </summary>
  /// <param name="keys">插件唯一标识</param>
  public void Stop(List<string> keys)
  {
    ArgumentNullException.ThrowIfNull(keys);
    foreach (var key in keys) Stop(key);
  }

  /// <summary>
  /// 执行插件
  /// </summary>
  /// <param name="msg">消息</param>
  /// <param name="command">命令，为空则执行所有插件</param>
  public void Invoke(string msg, string command = "")
  {
    IReadOnlyList<IPlugin> list = string.IsNullOrWhiteSpace(command)
      ? Plugins
      : [.. Plugins.Where(x => x.Command == command)];

    foreach (var item in list)
      try
      {
        item.Invoke(msg, GetConfigPath(item));
      }
      catch (Exception e)
      {
        Log(item, e.ToString());
      }
  }

  /// <summary>
  /// 执行指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  /// <param name="msg">消息</param>
  public void InvokePlugin(string key, string msg)
  {
    var plugin = Plugins.FirstOrDefault(x => x.Key == key)
      ?? throw new KeyNotFoundException($"The Key '{key}' not in Plugins");
    try
    {
      plugin.Invoke(msg, GetConfigPath(plugin));
    }
    catch (Exception e)
    {
      Log(plugin, e.ToString());
      throw;
    }
  }

  private string GetConfigPath(IPlugin plugin) =>
    Path.Combine(_config.ConfigPath, plugin.Name + ".json");

  /// <summary>
  /// 扫描插件目录下的所有 DLL
  /// </summary>
  private IEnumerable<string> EnumeratePluginFiles()
  {
    try
    {
      return Directory.Exists(_config.PluginPath)
        ? Directory.GetFiles(_config.PluginPath, "*.dll", SearchOption.AllDirectories)
        : [];
    }
    catch (Exception e)
    {
      LogLoadError(_config.PluginPath, e);
      return [];
    }
  }

  /// <summary>
  /// 加载单个程序集，返回其中的插件实例及所属上下文；无插件或加载失败时返回 null
  /// </summary>
  private AssemblyLoadResult? LoadAssembly(string path)
  {
    var context = new PluginLoadContext(path, _config.DependencePath);
    List<IPlugin> plugins = [];

    try
    {
      var assembly = context.LoadFromAssemblyPath(path);
      Type[] types;
      try
      {
        types = assembly.GetTypes();
      }
      catch (ReflectionTypeLoadException e)
      {
        types = e.Types.Where(t => t is not null).Cast<Type>().ToArray();
      }

      foreach (var type in types)
      {
        if (type.IsAbstract || type.IsInterface || !typeof(IPlugin).IsAssignableFrom(type)) continue;
        if (type.GetConstructor(Type.EmptyTypes) is null) continue;

        try
        {
          plugins.Add((IPlugin)Activator.CreateInstance(type)!);
        }
        catch (Exception e)
        {
          LogLoadError($"{path} -> {type.FullName}", e);
        }
      }
    }
    catch (Exception e)
    {
      LogLoadError(path, e);
      TryUnloadContext(context);
      return null;
    }

    if (plugins.Count == 0)
    {
      TryUnloadContext(context);
      return null;
    }

    return new AssemblyLoadResult { Context = context, Plugins = plugins };
  }

  private bool AddPlugin(IPlugin plugin, PluginLoadContext context)
  {
    lock (_sync)
    {
      if (_plugins.Any(p => p.Key == plugin.Key)) return false;
      _plugins.Add(plugin);
      _contexts[plugin] = context;
      return true;
    }
  }

  private void RemovePlugin(IPlugin plugin)
  {
    PluginLoadContext? context;
    var unload = false;
    lock (_sync)
    {
      var index = _plugins.FindIndex(p => ReferenceEquals(p, plugin));
      if (index < 0) return;
      _plugins.RemoveAt(index);

      if (_contexts.Remove(plugin, out context))
        unload = !_contexts.Values.Any(c => ReferenceEquals(c, context));
    }

    // 同程序集下还有其他插件时保留上下文，否则彻底卸载
    if (unload && context is not null)
      TryUnloadContext(context);
  }

  private static void TryUnloadContext(PluginLoadContext context)
  {
    try { context.Unload(); }
    catch { /* 卸载失败不应影响其余插件 */ }
  }

  private sealed class AssemblyLoadResult
  {
    public required PluginLoadContext Context { get; init; }
    public required List<IPlugin> Plugins { get; init; }
  }

  private static readonly object _logLock = new();
  /// <summary>
  /// 日志
  /// </summary>
  public void Log(IPlugin plugin, string content)
  {
    List<string> msg = [];
    var fullPath = Path.Combine(_config.LogPath, plugin.Name + "-" + DateTime.Now.ToString("yyyy-MM") + ".log");

    msg.Add("---------- START ----------");
    msg.Add($"---------- Key:{plugin.Key};Name:{plugin.Name};Version:{plugin.Version};Date:{DateTime.Now:yyyy-MM-dd HH:mm:ss};Type:ERROR ----------");
    msg.Add(content);
    msg.Add("---------- END ----------");

    lock (_logLock)
      File.AppendAllLines(fullPath, msg);
  }

  private void LogLoadError(string source, Exception error)
  {
    try
    {
      List<string> msg =
      [
        "---------- START ----------",
        $"---------- Source:{source};Date:{DateTime.Now:yyyy-MM-dd HH:mm:ss};Type:LOAD_ERROR ----------",
        error.ToString(),
        "---------- END ----------"
      ];
      lock (_logLock)
        File.AppendAllLines(Path.Combine(_config.LogPath, $"PluginManager-{DateTime.Now:yyyy-MM}.log"), msg);
    }
    catch { /* 日志失败不影响插件加载 */ }
  }

  /// <summary>
  /// 卸载所有插件并释放其程序集占用
  /// </summary>
  public async Task UnloadAsync()
  {
    Stop();
    await Task.Yield();

    // 上下文卸载是延迟生效的，触发两轮回收确保 DLL 文件句柄释放
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
  }

  public async ValueTask DisposeAsync()
  {
    await UnloadAsync().ConfigureAwait(false);
  }
}
