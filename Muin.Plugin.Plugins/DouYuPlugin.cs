using System.Text.Json;
using Muin.Plugin.Hosting;

namespace Muin.QQBotPlugin.Plugins;

/// <summary>
/// 斗鱼直播查询插件。由旧版 UnifyBot / IPluginBase 插件迁移到 Muin.Plugin 接口。
/// 接口：https://www.douyu.com/betard/{房间号}
/// </summary>
public sealed class DouYuPlugin : LivePluginBase
{
  public override string Name { get; set; } = "斗鱼直播";
  public override string Key { get; set; } = "douyu.live";
  public override string Version { get; set; } = "0.0.2";
  public override string Author { get; set; } = "子墨Jaffoo";
  public override string Command { get; set; } = "斗鱼直播";
  public override string Desc { get; set; } = "斗鱼直播查询 / 关注 / 开播通知，输入【斗鱼直播+房间号】";

  protected override string Prefix => "斗鱼";
  protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

  protected override async Task<(List<PluginMessage> messages, bool isLive)> CheckLiveAsync(string roomId, HttpClient http)
  {
    var json = await http.GetStringAsync("https://www.douyu.com/betard/" + Uri.EscapeDataString(roomId));
    using var doc = JsonDocument.Parse(json);
    if (!doc.RootElement.TryGetProperty("room", out var room))
      return ([Text("未找到该直播间")], false);

    var nickname = ReadString(room, "nickname");
    var showStatus = ReadInt(room, "show_status");
    var videoLoop = ReadInt(room, "videoLoop");
    if (videoLoop == 1 || showStatus != 1)
      return ([Text(nickname + "暂未开播")], false);

    var showTime = ReadString(room, "show_time");
    var startTime = "";
    if (!string.IsNullOrEmpty(showTime))
    {
      try { startTime = TimeStampToDate(showTime).ToString("yyyy/MM/dd HH:mm:ss"); }
      catch { startTime = showTime; }
    }

    List<PluginMessage> messages =
    [
      Text("主播：" + nickname + "正在直播"),
      Text("标题：" + ReadString(room, "room_name")),
      Text("开播时间：" + startTime),
      Text("封面："),
    ];
    var cover = NormalizeUrl(ReadString(room, "room_pic"));
    if (!string.IsNullOrWhiteSpace(cover)) messages.Add(Image(cover));
    return (messages, true);
  }
}
