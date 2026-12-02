namespace Muin.Plugin.Hosting;

/// <summary>
/// 插件接口
/// </summary>
public interface IPlugin
{
  /// <summary>
  /// 插件名
  /// </summary>
  string Name { get; set; }

  /// <summary>
  /// 插件唯一标识，不可重复
  /// </summary>
  string Key { get; set; }

  /// <summary>
  /// 版本
  /// </summary>
  string Version { get; set; }

  /// <summary>
  /// 作者
  /// </summary>
  string Author { get; set; }

  /// <summary>
  /// 命令
  /// </summary>
  string Command { get; set; }

  /// <summary>
  /// 插件接收并处理
  /// </summary>
  /// <param name="msg"></param>
  /// <returns></returns>
  List<PluginMessage> Invoke(string msg, string configPath);
}
