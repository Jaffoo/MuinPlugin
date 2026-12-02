using System.Text.Json;

namespace Muin.QQBotPlugin.Plugins;

/// <summary>
/// 插件配置存储。以 JSON 键值文件替代旧框架的 GetConfig / SaveConfig，
/// 文件路径由 <see cref="Muin.Plugin.Hosting.IPluginContext.ConfigPath"/> 提供。
/// </summary>
internal sealed class PluginConfigStore
{
  // 定时任务与消息处理可能并发读写同一配置文件，全局串行化读写
  private static readonly Lock FileLock = new();

  private readonly string _path;
  private readonly Dictionary<string, string> _values;

  public PluginConfigStore(string path)
  {
    _path = path;
    _values = Read(path);
  }

  private static Dictionary<string, string> Read(string path)
  {
    lock (FileLock)
    {
      try
      {
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
          ?? new(StringComparer.OrdinalIgnoreCase);
      }
      catch
      {
        // 配置损坏时不阻断插件运行，按空配置重新开始
        return new(StringComparer.OrdinalIgnoreCase);
      }
    }
  }

  public string Get(string key)
  {
    lock (FileLock)
      return _values.TryGetValue(key, out var value) ? value : "";
  }

  public void Set(string key, string value)
  {
    lock (FileLock)
    {
      _values[key] = value;
      var dir = Path.GetDirectoryName(_path);
      if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
      File.WriteAllText(_path, JsonSerializer.Serialize(_values, new JsonSerializerOptions
      {
        WriteIndented = true
      }));
    }
  }
}
