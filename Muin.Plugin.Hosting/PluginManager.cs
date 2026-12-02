using System.Reflection;
using FluentScheduler;

namespace Muin.Plugin.Hosting;

/// <summary>
/// 宿主侧的插件管理器
/// </summary>
public sealed class PluginManager : IAsyncDisposable
{
  private readonly PluginConfig _config;

  // 所有插件共享的连接池；交给插件的 HttpClient 只是不拥有 handler 的壳，可安全 Dispose
  private readonly SocketsHttpHandler _httpHandler = new();
  private static readonly TimeSpan _httpTimeout = TimeSpan.FromSeconds(30);

  private HttpClient CreateHttpClient() => new(_httpHandler, disposeHandler: false)
  {
    Timeout = _httpTimeout
  };

  // 保护插件集合、上下文映射与任务表，避免执行过程中加载/卸载导致集合被修改
  private readonly Lock _sync = new();
  private readonly List<IPlugin> _plugins = [];
  private readonly Dictionary<IPlugin, PluginLoadContext> _loadContexts =
    new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IPlugin, PluginContext> _pluginContexts =
    new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<string, TaskEntry> _tasks = [];

  // 禁用状态由管理器维护，与插件实例/程序集生命周期分离
  private readonly HashSet<string> _disabledKeys = new(StringComparer.Ordinal);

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
  /// 当前所有插件的定时任务状态（纯数据快照，可安全序列化与缓存，不暴露调度器）
  /// </summary>
  public IReadOnlyList<PluginTaskStatus> Tasks
  {
    get { lock (_sync) return [.. _tasks.Values.Select(t => t.Snapshot())]; }
  }

  /// <summary>
  /// 当前被禁用的插件 Key（返回快照）
  /// </summary>
  public IReadOnlyList<string> DisabledKeys
  {
    get { lock (_sync) return [.. _disabledKeys.OrderBy(x => x, StringComparer.Ordinal)]; }
  }

  /// <summary>
  /// 主动推送通道，由宿主在加载插件前注入。返回消息是否已被受理，
  /// 同步返回以免阻塞调度线程，实际发送由宿主自行排队处理。
  /// 未注入时 <see cref="IPluginContext.Push"/> 返回 false。
  /// </summary>
  public Func<string, PluginTargetType, IReadOnlyList<PluginMessage>, bool>? MessageSender { get; set; }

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
  /// 禁用所有插件（停任务 → OnUnload → 移出集合 → 卸载上下文）
  /// </summary>
  public void Stop()
  {
    foreach (var plugin in Plugins)
    {
      CancelPluginTasks(plugin);
      RemovePlugin(plugin);
    }
  }

  /// <summary>
  /// 禁用指定插件（停任务 → OnUnload → 移出集合 → 卸载上下文）
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Stop(string key)
  {
    foreach (var plugin in Plugins.Where(p => p.Key == key))
    {
      CancelPluginTasks(plugin);
      RemovePlugin(plugin);
    }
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
  /// 暂时禁用插件：保留实例与任务，但不响应消息，定时任务触发时直接跳过
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Disable(string key)
  {
    if (string.IsNullOrWhiteSpace(key)) return;
    lock (_sync)
      _disabledKeys.Add(key);
  }

  /// <summary>
  /// 重新启用插件；若插件尚未加载，会在加载后保持禁用
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Enable(string key)
  {
    if (string.IsNullOrWhiteSpace(key)) return;
    lock (_sync)
      _disabledKeys.Remove(key);
  }

  /// <summary>
  /// 判断插件是否已启用（未加载的 Key 默认视为启用）
  /// </summary>
  public bool IsEnabled(string key)
  {
    lock (_sync)
      return !_disabledKeys.Contains(key);
  }

  /// <summary>
  /// 执行插件
  /// </summary>
  /// <param name="msg">消息</param>
  /// <param name="command">命令，为空则执行所有插件</param>
  /// <returns>各插件的执行结果（含插件标识），执行异常的插件不出现在结果中</returns>
  public IReadOnlyList<PluginInvokeResult> Invoke(string msg, string command = "")
  {
    IReadOnlyList<IPlugin> list;
    lock (_sync)
    {
      IEnumerable<IPlugin> source = string.IsNullOrWhiteSpace(command)
        ? _plugins
        : _plugins.Where(x => x.Command == command);
      list = [.. source.Where(x => !_disabledKeys.Contains(x.Key))];
    }

    List<PluginInvokeResult> results = [];
    foreach (var item in list)
      try
      {
        var (success, messages) = item.Invoke(msg, GetPluginContext(item));
        if (!success) continue;
        results.Add(new PluginInvokeResult(
          item.Key,
          item.Name,
          messages
          ));
      }
      catch (Exception e)
      {
        Log(item, e.ToString());
      }
    return results;
  }

  /// <summary>
  /// 执行指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  /// <param name="msg">消息</param>
  /// <returns>插件返回的消息列表</returns>
  public List<PluginMessage> InvokePlugin(string key, string msg)
  {
    IPlugin plugin;
    lock (_sync)
    {
      plugin = _plugins.FirstOrDefault(x => x.Key == key)
        ?? throw new KeyNotFoundException($"The Key '{key}' not in Plugins");
      if (_disabledKeys.Contains(key))
        throw new InvalidOperationException($"The plugin '{key}' is disabled");
    }
    try
    {
      var (success, messages) = plugin.Invoke(msg, GetPluginContext(plugin));
      if (success) return messages;
      return [];
    }
    catch (Exception e)
    {
      Log(plugin, e.ToString());
      throw;
    }
  }

  private PluginContext GetPluginContext(IPlugin plugin)
  {
    lock (_sync)
    {
      if (_pluginContexts.TryGetValue(plugin, out var context)) return context;
      context = new PluginContext(this, plugin);
      _pluginContexts[plugin] = context;
      return context;
    }
  }

  private string GetConfigPath(IPlugin plugin) =>
    Path.Combine(_config.ConfigPath, plugin.Name + ".json");

  /// <summary>
  /// 注册定时任务（由插件上下文回调）
  /// </summary>
  private string Schedule(IPlugin plugin, string taskKey, string cronExpression, string message)
  {
    if (string.IsNullOrWhiteSpace(taskKey)) throw new ArgumentException("taskKey 不能为空", nameof(taskKey));

    var identifier = TaskIdentifier(plugin.Key, taskKey);
    Schedule schedule;
    try
    {
      schedule = new Schedule(
        _ => InvokeScheduled(plugin, message, identifier),
        cronExpression);
    }
    catch (Exception e)
    {
      Log(plugin, $"注册定时任务 {taskKey} 失败：{e}");
      throw;
    }
    return RegisterTask(plugin, taskKey, schedule, message, cronExpression);
  }

  /// <summary>
  /// 注册固定间隔定时任务（由插件上下文回调）
  /// </summary>
  private string Schedule(IPlugin plugin, string taskKey, TimeSpan interval, string message)
  {
    if (string.IsNullOrWhiteSpace(taskKey)) throw new ArgumentException("taskKey 不能为空", nameof(taskKey));
    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);

    var identifier = TaskIdentifier(plugin.Key, taskKey);
    Schedule schedule;
    try
    {
      schedule = new Schedule(
        _ => InvokeScheduled(plugin, message, identifier),
        run => run.Every(interval));
    }
    catch (Exception e)
    {
      Log(plugin, $"注册定时任务 {taskKey} 失败：{e}");
      throw;
    }
    return RegisterTask(plugin, taskKey, schedule, message, $"Every {interval}");
  }

  private string RegisterTask(IPlugin plugin, string taskKey, Schedule schedule, string message, string expression)
  {
    var identifier = TaskIdentifier(plugin.Key, taskKey);

    lock (_sync)
    {
      // 同一 taskKey 重复注册：覆盖旧任务
      if (_tasks.Remove(identifier, out var old))
        TryStopTask(old);

      var entry = new TaskEntry(
        identifier,
        new PluginTaskInfo(plugin.Key, taskKey, message, expression),
        schedule);

      schedule.JobEnded += (_, e) =>
      {
        if (e.Exception is not null)
          Log(plugin, $"定时任务 {taskKey} 执行异常：{e.Exception}");
      };
      _tasks[identifier] = entry;
      schedule.Start();
      return identifier;
    }
  }

  /// <summary>
  /// 定时任务到点回调插件，并记录执行统计
  /// </summary>
  private Task InvokeScheduled(IPlugin plugin, string message, string identifier)
  {
    TaskEntry? entry;
    lock (_sync)
    {
      // 插件已卸载、被禁用或任务已被移除时不再执行
      if (!_plugins.Contains(plugin) || _disabledKeys.Contains(plugin.Key)) return Task.CompletedTask;
      if (!_tasks.TryGetValue(identifier, out entry)) return Task.CompletedTask;
    }

    entry.MarkStarted();
    try
    {
      plugin.Invoke(message, GetPluginContext(plugin));
      entry.MarkFinished(null);
    }
    catch (Exception e)
    {
      entry.MarkFinished(e);
      Log(plugin, $"定时任务执行异常：{e}");
    }
    return Task.CompletedTask;
  }

  /// <summary>
  /// 暂停定时任务：停止调度但保留任务与其执行统计，可用 <see cref="ResumeTask"/> 恢复
  /// </summary>
  /// <param name="identifier">任务唯一标识（<see cref="Tasks"/> 中的 Identifier）</param>
  /// <returns>任务存在且此前处于运行状态时返回 true</returns>
  public bool PauseTask(string identifier)
  {
    lock (_sync)
    {
      if (!_tasks.TryGetValue(identifier, out var entry) || !entry.Schedule.Running) return false;
      entry.Schedule.Stop();
      return true;
    }
  }

  /// <summary>
  /// 恢复被暂停的定时任务
  /// </summary>
  /// <returns>任务存在、此前已暂停且所属插件仍已加载时返回 true</returns>
  public bool ResumeTask(string identifier)
  {
    lock (_sync)
    {
      if (!_tasks.TryGetValue(identifier, out var entry) || entry.Schedule.Running) return false;
      // 插件已卸载时不恢复，避免出现「显示运行却永不执行」的幽灵任务
      if (!_plugins.Any(p => p.Key == entry.Info.PluginKey)) return false;
      entry.Schedule.Start();
      return true;
    }
  }

  /// <summary>
  /// 立即手动执行一次定时任务（不改变调度状态，执行结果计入统计）
  /// </summary>
  public bool TriggerTask(string identifier)
  {
    IPlugin? plugin;
    string message;
    lock (_sync)
    {
      if (!_tasks.TryGetValue(identifier, out var entry)) return false;
      if (_disabledKeys.Contains(entry.Info.PluginKey)) return false;
      plugin = _plugins.FirstOrDefault(p => p.Key == entry.Info.PluginKey);
      message = entry.Info.Message;
    }
    if (plugin is null) return false;

    // InvokeScheduled 内部同步执行完毕，忽略其占位 Task
    _ = InvokeScheduled(plugin, message, identifier);
    return true;
  }

  /// <summary>
  /// 停止并移除指定定时任务
  /// </summary>
  public bool RemoveTask(string identifier)
  {
    TaskEntry? entry;
    lock (_sync)
      _tasks.Remove(identifier, out entry);

    if (entry is null) return false;
    TryStopTask(entry);
    return true;
  }

  /// <summary>
  /// 获取指定定时任务的当前状态快照
  /// </summary>
  public PluginTaskStatus? GetTask(string identifier)
  {
    lock (_sync)
      return _tasks.TryGetValue(identifier, out var entry) ? entry.Snapshot() : null;
  }

  private bool CancelTask(IPlugin plugin, string taskKey)
  {
    var identifier = TaskIdentifier(plugin.Key, taskKey);
    TaskEntry? entry;
    lock (_sync)
      _tasks.Remove(identifier, out entry);

    if (entry is null) return false;
    TryStopTask(entry);
    return true;
  }

  /// <summary>
  /// 停止并清除指定插件的全部定时任务（卸载前调用）
  /// </summary>
  private void CancelPluginTasks(IPlugin plugin)
  {
    TaskEntry[] tasks;
    lock (_sync)
    {
      tasks = [.. _tasks.Values.Where(t => t.Info.PluginKey == plugin.Key)];
      foreach (var task in tasks)
        _tasks.Remove(task.Identifier);
    }

    foreach (var task in tasks)
      TryStopTask(task);
  }

  private IReadOnlyList<PluginTaskStatus> GetTasks(IPlugin plugin)
  {
    lock (_sync)
      return [.. _tasks.Values.Where(t => t.Info.PluginKey == plugin.Key).Select(t => t.Snapshot())];
  }

  private static string TaskIdentifier(string pluginKey, string taskKey) => $"{pluginKey}::{taskKey}";

  private static void TryStopTask(TaskEntry entry)
  {
    try
    {
      entry.Schedule.Stop();
    }
    catch { /* 停止失败不应影响其余任务 */ }
  }

  /// <summary>
  /// 扫描插件目录下的所有 DLL
  /// </summary>
  private string[] EnumeratePluginFiles()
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
        types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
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
      _loadContexts[plugin] = context;
    }

    // 加入集合后再回调，保证 context 可用、注册的任务立即生效
    try
    {
      plugin.OnLoad(GetPluginContext(plugin));
      return true;
    }
    catch (Exception e)
    {
      Log(plugin, $"OnLoad 执行异常：{e}");
      // 回滚：清掉 OnLoad 中可能已注册的任务，移出集合但不调 OnUnload（初始化未完成）
      CancelPluginTasks(plugin);
      RemovePlugin(plugin, notify: false);
      return false;
    }
  }

  private void RemovePlugin(IPlugin plugin, bool notify = true)
  {
    PluginLoadContext? context;
    var unload = false;
    lock (_sync)
    {
      var index = _plugins.FindIndex(p => ReferenceEquals(p, plugin));
      if (index < 0) return;
      _plugins.RemoveAt(index);
      _pluginContexts.Remove(plugin);

      if (_loadContexts.Remove(plugin, out context))
        unload = !_loadContexts.Values.Any(c => ReferenceEquals(c, context));
    }

    // 先通知插件释放资源，再卸载程序集；失败只记日志，不阻断卸载
    if (notify) TryOnUnload(plugin);

    // 同程序集下还有其他插件时保留上下文，否则彻底卸载
    if (unload && context is not null)
      TryUnloadContext(context);
  }

  private void TryOnUnload(IPlugin plugin)
  {
    try { plugin.OnUnload(); }
    catch (Exception e) { Log(plugin, $"OnUnload 执行异常：{e}"); }
  }

  private static void TryUnloadContext(PluginLoadContext context)
  {
    try { context.Unload(); }
    catch { /* 卸载失败不应影响其余插件 */ }
  }

  /// <summary>
  /// 任务内部条目：持有调度器实例与运行时统计。仅由管理器在锁内访问，不对外暴露。
  /// </summary>
  private sealed class TaskEntry(string identifier, PluginTaskInfo info, Schedule schedule)
  {
    // 统计由 FluentScheduler 的回调线程写入、由查询线程读取，用独立锁避免与 _sync 相互嵌套
    private readonly Lock _stateLock = new();
    private long _runCount;
    private long _failureCount;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _lastRunTime;
    private DateTimeOffset? _lastSuccessTime;
    private TimeSpan? _lastDuration;
    private string? _lastError;

    public string Identifier { get; } = identifier;
    public PluginTaskInfo Info { get; } = info;
    public Schedule Schedule { get; } = schedule;

    public void MarkStarted()
    {
      lock (_stateLock)
      {
        _startedAt = DateTimeOffset.Now;
        _runCount++;
      }
    }

    public void MarkFinished(Exception? error)
    {
      lock (_stateLock)
      {
        var now = DateTimeOffset.Now;
        if (_startedAt is not null) _lastDuration = now - _startedAt.Value;
        _lastRunTime = now;
        if (error is null)
        {
          _lastSuccessTime = now;
          _lastError = null;
        }
        else
        {
          _failureCount++;
          _lastError = error.ToString();
        }
      }
    }

    /// <summary>生成纯数据状态快照；调用方需持有 _sync</summary>
    public PluginTaskStatus Snapshot()
    {
      lock (_stateLock)
        return new PluginTaskStatus(
          Identifier,
          Info.PluginKey,
          Info.TaskKey,
          Info.Message,
          Info.Schedule,
          Schedule.Running,
          ToOffset(Schedule.NextRun),
          _lastRunTime,
          _lastSuccessTime,
          _runCount,
          _failureCount,
          _lastDuration,
          _lastError);
    }

    private static DateTimeOffset? ToOffset(DateTime? value) =>
      value is null ? null : new DateTimeOffset(value.Value);
  }

  /// <summary>
  /// 插件上下文实现，代理到管理器的调度与配置服务
  /// </summary>
  private sealed class PluginContext(PluginManager manager, IPlugin plugin) : IPluginContext
  {
    public string ConfigPath => manager.GetConfigPath(plugin);
    public HttpClient HttpClient => manager.CreateHttpClient();
    public string Schedule(string taskKey, string cronExpression, string message) =>
      manager.Schedule(plugin, taskKey, cronExpression, message);
    public string Schedule(string taskKey, TimeSpan interval, string message) =>
      manager.Schedule(plugin, taskKey, interval, message);
    public bool Cancel(string taskKey) => manager.CancelTask(plugin, taskKey);
    public IReadOnlyList<PluginTaskStatus> Tasks => manager.GetTasks(plugin);

    public bool Push(string targetId, PluginTargetType targetType, IReadOnlyList<PluginMessage> messages)
    {
      var sender = manager.MessageSender;
      if (sender is null)
      {
        manager.Log(plugin, "主动推送失败：宿主未配置 MessageSender");
        return false;
      }
      try
      {
        return sender(targetId, targetType, messages);
      }
      catch (Exception e)
      {
        // 推送通道异常不应让定时任务被判定为执行失败
        manager.Log(plugin, $"主动推送异常：{e}");
        return false;
      }
    }
  }

  private sealed class AssemblyLoadResult
  {
    public required PluginLoadContext Context { get; init; }
    public required List<IPlugin> Plugins { get; init; }
  }

  private static readonly Lock _logLock = new();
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
    msg.Add("");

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
        "---------- END ----------",
        ""
      ];
      lock (_logLock)
        File.AppendAllLines(Path.Combine(_config.LogPath, $"PluginManager-{DateTime.Now:yyyy-MM}.log"), msg);
    }
    catch { /* 日志失败不影响插件加载 */ }
  }

  /// <summary>
  /// 停止所有定时任务并卸载所有插件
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
    _httpHandler.Dispose();
  }
}
