using System.Net.Http.Json;
using System.Text.Json;
using Muin.Plugin.Hosting;

namespace Muin.QQBotPlugin.Plugins;

/// <summary>
/// 直播查询类插件的公共逻辑：关注 / 通知用户管理、定时轮询开播状态、开播推送。
/// 消息通过 <see cref="PluginMessage"/> 返回；定时任务触发时的开播通知，
/// 通过配置里的 NotifyUrl 回调宿主接口主动推送（宿主负责真正发送 QQ 消息）。
/// </summary>
public abstract class LivePluginBase : IPlugin
{
  public abstract string Name { get; set; }
  public abstract string Key { get; set; }
  public abstract string Version { get; set; }
  public abstract string Author { get; set; }
  public abstract string Command { get; set; }
  public abstract string Desc { get; set; }

  /// <summary>命令前缀，例如「斗鱼」</summary>
  protected abstract string Prefix { get; }

  /// <summary>开播状态轮询间隔</summary>
  protected abstract TimeSpan Interval { get; }

  private const string TaskKey = "live-check";
  private const string TimerMessage = "check";
  // 旧版本写死在配置里的地址，端口与实际宿主不符；启动时由环境变量注入后自动修正
  private const string LegacyNotifyUrl = "http://127.0.0.1:8001/api/plugin/notify";
  private const string NotifyUrlVariable = "MUIN_PLUGIN_NOTIFY_URL";
  private const string NotifyTokenVariable = "MUIN_PLUGIN_NOTIFY_TOKEN";

  /// <summary>查询单个直播间状态</summary>
  protected abstract Task<(List<PluginMessage> messages, bool isLive)> CheckLiveAsync(string roomId, HttpClient http);

  /// <summary>插件加载：校正主动推送地址、写入默认配置并注册定时轮询</summary>
  public void OnLoad(IPluginContext context)
  {
    var store = new PluginConfigStore(context.ConfigPath);
    var configured = store.Get("NotifyUrl");
    var injected = Environment.GetEnvironmentVariable(NotifyUrlVariable);
    // 宿主每次启动按实际监听端口注入；仅当配置为空或仍是旧默认值时覆盖，保留用户自定义地址
    var url = !string.IsNullOrWhiteSpace(injected) &&
              (string.IsNullOrWhiteSpace(configured) || configured == LegacyNotifyUrl)
      ? injected
      : (string.IsNullOrWhiteSpace(configured) ? LegacyNotifyUrl : configured);
    if (url != configured) store.Set("NotifyUrl", url);
    context.Schedule(TaskKey, Interval, TimerMessage);
  }

  /// <summary>插件卸载：定时任务由管理器统一停止，此处无需额外释放</summary>
  public void OnUnload() { }

  public (bool success, List<PluginMessage> messages) Invoke(string msg, IPluginContext context)
  {
    if (string.IsNullOrWhiteSpace(msg)) return (false, []);

    // 定时任务触发的消息：轮询状态，返回值会被管理器忽略，通知走主动推送
    if (msg == TimerMessage)
    {
      CheckLiveTimer(context);
      return (false, []);
    }

    var store = new PluginConfigStore(context.ConfigPath);
    var text = msg.Trim();
    var prefix = Prefix;

    if (text == prefix + "关注" || text == prefix + "关注列表")
    {
      var rooms = store.Get("RoomId");
      return Ok(Text(string.IsNullOrWhiteSpace(rooms) ? "未关注任何主播" : "已关注：" + rooms));
    }

    if (text.StartsWith(prefix + "直播", StringComparison.Ordinal))
    {
      var id = text[(prefix + "直播").Length..].Trim();
      if (string.IsNullOrEmpty(id)) return Ok(Text("用法：" + prefix + "直播+房间号"));
      try
      {
        using var http = context.HttpClient;
        var (messages, _) = CheckLiveAsync(id, http).GetAwaiter().GetResult();
        return (true, messages);
      }
      catch (Exception e)
      {
        return Ok(Text("查询失败：" + e.Message));
      }
    }

    if (text.StartsWith(prefix + "关注", StringComparison.Ordinal))
    {
      var id = text[(prefix + "关注").Length..].Trim();
      if (string.IsNullOrEmpty(id)) return Ok(Text("用法：" + prefix + "关注+房间号"));
      var rooms = SplitList(store.Get("RoomId"));
      if (rooms.Remove(id))
      {
        store.Set("RoomId", JoinList(rooms));
        store.Set("LiveStatus", RemoveStatus(store.Get("LiveStatus"), id));
        return Ok(Text("已取消关注 " + id));
      }
      rooms.Add(id);
      store.Set("RoomId", JoinList(rooms));
      return Ok(Text("已关注 " + id));
    }

    if (text.StartsWith(prefix + "通知", StringComparison.Ordinal))
    {
      var user = text[(prefix + "通知").Length..].Trim();
      if (string.IsNullOrEmpty(user)) return Ok(Text("用法：" + prefix + "通知+用户OpenID"));
      var users = SplitList(store.Get("Users"));
      if (users.Remove(user))
      {
        store.Set("Users", JoinList(users));
        return Ok(Text("已删除通知用户 " + user));
      }
      users.Add(user);
      store.Set("Users", JoinList(users));
      return Ok(Text("已添加通知用户 " + user));
    }

    if (text == prefix + "帮助")
      return Ok(Text(HelpText()));

    // 不是本插件的命令：不产生消息，避免干扰其它插件
    return (false, []);
  }

  private string HelpText() =>
    $"{Prefix}直播+房间号：查询直播状态\n" +
    $"{Prefix}关注：查看已关注\n" +
    $"{Prefix}关注+房间号：关注 / 取消关注\n" +
    $"{Prefix}通知+用户OpenID：添加 / 移除开播通知用户\n" +
    $"{Prefix}帮助：查看帮助";

  /// <summary>定时轮询：状态由未开播变为开播时推送通知</summary>
  private void CheckLiveTimer(IPluginContext context)
  {
    var store = new PluginConfigStore(context.ConfigPath);
    var rooms = SplitList(store.Get("RoomId"));
    if (rooms.Count == 0) return;

    using var http = context.HttpClient;
    foreach (var room in rooms)
    {
      try
      {
        var (messages, isLive) = CheckLiveAsync(room, http).GetAwaiter().GetResult();
        var status = store.Get("LiveStatus");
        if (ReadStatus(status, room) == isLive) continue;
        store.Set("LiveStatus", WriteStatus(status, room, isLive));
        if (isLive) NotifyAsync(context, store, messages).GetAwaiter().GetResult();
      }
      catch (Exception e)
      {
        WriteLog(context, $"轮询 {room} 失败：{e}");
      }
    }
  }

  /// <summary>回调宿主接口，把开播消息推送给每个通知用户</summary>
  private static async Task NotifyAsync(
    IPluginContext context,
    PluginConfigStore store,
    IReadOnlyList<PluginMessage> messages)
  {
    var url = store.Get("NotifyUrl");
    var users = SplitList(store.Get("Users"));
    if (string.IsNullOrWhiteSpace(url) || users.Count == 0 || messages.Count == 0) return;

    using var http = context.HttpClient;
    foreach (var user in users)
    {
      var payload = new
      {
        TargetId = user,
        TargetType = "c2c",
        Messages = messages.Select(m => new
        {
          Type = (int)m.Type,
          SupType = m.SupType.HasValue ? (int)m.SupType.Value : (int?)null,
          Content = m.Content
        }).ToArray()
      };
      try
      {
        using var response = await http.PostAsJsonAsync(url, payload);
        if (!response.IsSuccessStatusCode)
          WriteLog(context, $"推送 {user} 失败：{(int)response.StatusCode} {response.StatusCode}");
      }
      catch (Exception e)
      {
        WriteLog(context, $"推送 {user} 异常：{e}");
      }
    }
  }

  private static void WriteLog(IPluginContext context, string content)
  {
    try
    {
      var path = Path.ChangeExtension(context.ConfigPath, ".log");
      var dir = Path.GetDirectoryName(path);
      if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
      File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {content}{Environment.NewLine}");
    }
    catch { /* 日志失败不影响插件 */ }
  }

  #region 配置读写助手
  private static List<string> SplitList(string value) =>
    string.IsNullOrWhiteSpace(value)
      ? []
      : [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

  private static string JoinList(List<string> list) => string.Join(",", list);

  // 沿用旧插件的 LiveStatus 格式：uid-true;uid-false;
  private static bool ReadStatus(string data, string uid) =>
    data.Contains(uid + "-true;", StringComparison.Ordinal);

  private static string WriteStatus(string data, string uid, bool live)
  {
    var value = uid + (live ? "-true" : "-false");
    if (data.Contains(uid + "-true", StringComparison.Ordinal) ||
        data.Contains(uid + "-false", StringComparison.Ordinal))
      return data.Replace(uid + "-true", value).Replace(uid + "-false", value);
    return data + value + ";";
  }

  private static string RemoveStatus(string data, string uid) =>
    data.Replace(uid + "-true;", "").Replace(uid + "-false;", "");
  #endregion

  #region JSON / 时间助手（两个直播站点接口共用）
  protected static string ReadString(JsonElement element, string name) =>
    element.TryGetProperty(name, out var value)
      ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
      : "";

  protected static int ReadInt(JsonElement element, string name)
  {
    if (!element.TryGetProperty(name, out var value)) return 0;
    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
    if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var text)) return text;
    return 0;
  }

  protected static string NormalizeUrl(string url) =>
    url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url;

  /// <summary>把 10 位（秒）或 13 位（毫秒）Unix 时间戳转成本地时间</summary>
  protected static DateTime TimeStampToDate(string stamp)
  {
    if (stamp.Length == 10) return DateTimeOffset.UnixEpoch.AddSeconds(long.Parse(stamp)).LocalDateTime;
    if (stamp.Length == 13) return DateTimeOffset.UnixEpoch.AddMilliseconds(long.Parse(stamp)).LocalDateTime;
    throw new ArgumentException("时间戳格式错误", nameof(stamp));
  }
  #endregion

  protected static PluginMessage Text(string content) => new()
  {
    Type = PlgMsgType.Text,
    Content = content
  };

  protected static PluginMessage Image(string url) => new()
  {
    Type = PlgMsgType.Image,
    SupType = PlgMsgSupType.Url,
    Content = url
  };

  protected static (bool success, List<PluginMessage> messages) Ok(params PluginMessage[] items) =>
    (true, new List<PluginMessage>(items));
}
