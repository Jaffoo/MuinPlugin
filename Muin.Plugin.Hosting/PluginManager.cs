namespace Muin.Plugin.Hosting;

/// <summary>
/// 宿主侧的插件管理器
/// </summary>
public sealed class PluginManager : IAsyncDisposable
{
  private readonly PluginConfig _config;
  /// <summary>
  /// 当前已加载的插件
  /// </summary>
  private readonly List<IPlugin> Plugins = [];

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
  /// 加载插件
  /// </summary>
  public void Load()
  {

  }

  /// <summary>
  /// 加载指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Load(string key)
  {

  }

  /// <summary>
  /// 加载指定插件
  /// </summary>
  /// <param name="keys">插件唯一标识</param>
  public void Load(List<string> keys)
  {

  }

  /// <summary>
  /// 禁用所有插件
  /// </summary>
  public void Stop()
  {

  }

  /// <summary>
  /// 禁用指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  public void Stop(string key)
  {

  }

  /// <summary>
  /// 禁用指定插件
  /// </summary>
  /// <param name="keys">插件唯一标识</param>
  public void Stop(List<string> keys)
  {

  }

  /// <summary>
  /// 执行插件
  /// </summary>
  /// <param name="msg">消息</param>
  /// <param name="command">命令</param>
  public void Invoke(string msg, string command = "")
  {
    var list = Plugins;
    if (string.IsNullOrWhiteSpace(command))
      list = [.. Plugins.Where(x => x.Command == command)];
    foreach (var item in list)
      try
      {
        item.Invoke(msg, Path.Combine(_config.ConfigPath, item.Name, ".json"));
      }
      catch (Exception e)
      {
        Log(item, e.Message);
        continue;
      }
  }

  /// <summary>
  /// 执行指定插件
  /// </summary>
  /// <param name="key">插件唯一标识</param>
  /// <param name="msg">消息</param>
  public void InvokePlugin(string key, string msg)
  {
    var plugin = Plugins.FirstOrDefault(x => x.Key == key) ?? throw new KeyNotFoundException("The Key not in Plugins");
    try
    {
      plugin.Invoke(msg, Path.Combine(_config.ConfigPath, plugin.Name, ".json"));
    }
    catch (Exception e)
    {
      Log(plugin, e.Message);
      throw;
    }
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

  public async Task UnloadAsync()
  {
    await Task.Delay(1);
  }

  public async ValueTask DisposeAsync()
  {
    await UnloadAsync().ConfigureAwait(false);
  }
}
