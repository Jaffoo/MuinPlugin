using Muin.Plugin.Hosting;

namespace Muin.QQBotPlugin.PluginTemp;

/// <summary>
/// 示例插件：调用 pearapi「60 秒读懂世界」图片接口，下载图片并返回本地路径。
/// 演示生命周期钩子、宿主共享 HttpClient、定时任务注册与图片消息返回。
/// </summary>
public sealed class DailyImagePlugin : IPlugin
{
  private const string ApiUrl = "https://api.pearapi.ai/api/60s/image/";
  private const string ScheduleKey = "daily-image";

  private HttpClient _http = null!;
  private string _imageDir = "";

  public string Name { get; set; } = "每日60秒图片";
  public string Key { get; set; } = "pear.60s.image";
  public string Version { get; set; } = "1.0.0";
  public string Author { get; set; } = "Muin";
  public string Command { get; set; } = "/60s";
  public string Desc { get; set; } = "调用 pearapi 获取「60 秒读懂世界」图片";

  public void OnLoad(IPluginContext context)
  {
    // 使用宿主提供的共享 HttpClient：不要 Dispose，底层连接池由管理器统一持有
    _http = context.HttpClient;

    // 图片放在配置文件同级目录，遵循「插件只访问自身目录」的约定
    _imageDir = Path.Combine(Path.GetDirectoryName(context.ConfigPath)!, "Images", Name);
    Directory.CreateDirectory(_imageDir);
  }

  public void OnUnload()
  {
    // 无独占资源需要释放；HttpClient 属于宿主，不能在这里 Dispose
  }

  public (bool success, List<PluginMessage> messages) Invoke(string msg, IPluginContext context)
  {
    switch (msg.Trim().ToLowerInvariant())
    {
      case "schedule":
        // cron 5 段：分 时 日 月 周；每天 8:00 触发，回调消息为 fetch
        context.Schedule(ScheduleKey, "0 8 * * *", "fetch");
        return (true, [Message("已注册定时任务：每天 8:00 拉取图片")]);

      case "cancel":
        var cancelled = context.Cancel(ScheduleKey);
        return (true, [Message(cancelled ? "已取消定时任务" : "未找到定时任务")]);

      default:
        return (true, Fetch());
    }
  }

  private List<PluginMessage> Fetch()
  {
    try
    {
      var path = DownloadAsync().GetAwaiter().GetResult();
      return
      [
        new PluginMessage
        {
          Type = PlgMsgType.Image,
          SupType = PlgMsgSupType.Path,
          Content = path
        }
      ];
    }
    catch (Exception)
    {
      throw;
    }
  }

  private async Task<string> DownloadAsync()
  {
    // 接口返回 302 跳转到 CDN 图片，HttpClient 默认跟随重定向
    using var response = await _http.GetAsync(ApiUrl);
    response.EnsureSuccessStatusCode();

    var mediaType = response.Content.Headers.ContentType?.MediaType;
    if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException($"接口返回的不是图片：{mediaType ?? "无 Content-Type"}");

    var path = Path.Combine(_imageDir, $"60s-{DateTime.Now:yyyy-MM-dd-HHmmss}.png");
    await File.WriteAllBytesAsync(path, await response.Content.ReadAsByteArrayAsync());
    return path;
  }

  private static PluginMessage Message(string content) =>
    new() { Content = content };
}
