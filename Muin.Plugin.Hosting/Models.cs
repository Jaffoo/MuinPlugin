namespace Muin.Plugin.Hosting;

/// <summary>
/// 返回消息类型
/// </summary>
public enum PlgMsgType
{
  Text,
  Link,
  Json,
  Xml,
  Html,
  Markdown,
  Image,
}

/// <summary>
/// 返回消息二级类型
/// </summary>
public enum PlgMsgSupType
{
  Url,
  Path,
  Base64,
}

/// <summary>
/// 返回消息
/// </summary>
public class PluginMessage
{
  /// <summary>
  /// 返回消息类型
  /// </summary>
  public PlgMsgType Type { get; set; }

  /// <summary>
  /// 返回消息二级类型
  /// </summary>
  public PlgMsgSupType? SupType { get; set; } = null;

  /// <summary>
  /// 返回内容
  /// </summary>
  public string Content { get; set; } = "";
}

/// <summary>
/// 消息构建
/// </summary>
public class MessageBuild
{
  private readonly List<PluginMessage> _msg = [];

  /// <summary>
  /// 文本
  /// </summary>
  /// <param name="content"></param>
  /// <returns></returns>
  public MessageBuild Text(string content)
  {
    _msg.Add(new() { Content = content, Type = PlgMsgType.Text });
    return this;
  }
  /// <summary>
  /// 链接
  /// </summary>
  /// <param name="link">链接</param>
  /// <returns></returns>
  public MessageBuild Link(string link)
  {
    _msg.Add(new() { Content = link, Type = PlgMsgType.Link });
    return this;
  }
  /// <summary>
  /// Json
  /// </summary>
  /// <param name="content">文本</param>
  /// <returns></returns>
  public MessageBuild Image(string content)
  {
    _msg.Add(new() { Content = content, Type = PlgMsgType.Json });
    return this;
  }
  /// <summary>
  /// XML
  /// </summary>
  /// <param name="content">文本</param>
  /// <returns></returns>
  public MessageBuild Xml(string content)
  {
    _msg.Add(new() { Content = content, Type = PlgMsgType.Xml });
    return this;
  }
  /// <summary>
  /// Markdown
  /// </summary>
  /// <param name="content">文本</param>
  /// <returns></returns>
  public MessageBuild Markdown(string content)
  {
    _msg.Add(new() { Content = content, Type = PlgMsgType.Markdown });
    return this;
  }
  /// <summary>
  /// Html
  /// </summary>
  /// <param name="content">文本</param>
  /// <returns></returns>
  public MessageBuild Html(string content)
  {
    _msg.Add(new() { Content = content, Type = PlgMsgType.Html });
    return this;
  }
  /// <summary>
  /// 图片
  /// </summary>
  /// <param name="url">链接</param>
  /// <returns></returns>
  public MessageBuild Image(string url, PlgMsgSupType imgType)
  {
    _msg.Add(new() { Content = url, Type = PlgMsgType.Image, SupType = imgType });
    return this;
  }
  /// <summary>
  /// 构建消息
  /// </summary>
  /// <returns></returns>
  public List<PluginMessage> Build() => _msg;
}

/// <summary>
/// 单次插件执行的结果
/// </summary>
/// <param name="PluginKey">插件唯一标识</param>
/// <param name="PluginName">插件名</param>
/// <param name="Messages">插件返回的消息列表</param>
public sealed record PluginInvokeResult(
  string PluginKey,
  string PluginName,
  IReadOnlyList<PluginMessage> Messages);

/// <summary>
/// 插件配置存储
/// </summary>
public class PluginConfig
{
  private static void InitPath(string path)
  {
    if (Directory.Exists(path) || string.IsNullOrWhiteSpace(path)) return;
    Directory.CreateDirectory(path);
  }
  private string _pluginPath = "";
  /// <summary>
  /// 插件目录
  /// </summary>
  public string PluginPath { get { InitPath(_pluginPath); return _pluginPath; } set => _pluginPath = value; }

  private string _dependencePath = "";
  /// <summary>
  /// 插件依赖第三方DLL目录
  /// </summary>
  public string DependencePath { get { InitPath(_dependencePath); return _dependencePath; } set => _dependencePath = value; }

  private string _logPath = "";
  /// <summary>
  /// 日志路径
  /// </summary>
  public string LogPath { get { InitPath(_logPath); return _logPath; } set => _logPath = value; }

  private string _configPath = "";
  /// <summary>
  /// 配置文件路径
  /// </summary>
  public string ConfigPath { get { InitPath(_configPath); return _configPath; } set => _configPath = value; }
}
