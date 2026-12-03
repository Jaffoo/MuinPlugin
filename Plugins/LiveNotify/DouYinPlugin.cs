using System.Text.Json;
using System.Text.RegularExpressions;
using LiveNotify;
using Muin.Plugin.Hosting;

namespace LiveNotify;

/// <summary>
/// 抖音直播查询插件。由旧版 UnifyBot / IPluginBase 插件迁移到 Muin.Plugin 接口。
/// 直播间信息从 https://live.douyin.com/{抖音号} 页面内嵌的 RSC 数据解析，
/// 用 BCL 的正则 + System.Text.Json 替代原来的 AngleSharp + Newtonsoft.Json，插件 DLL 零外部依赖。
/// </summary>
public sealed partial class DouYinPlugin : LivePluginBase
{
  public override string Name { get; set; } = "抖音直播";
  public override string Key { get; set; } = "douyin";
  public override string Version { get; set; } = "0.0.2";
  public override string Author { get; set; } = "子墨Jaffoo";
  public override string Desc { get; set; } = "抖音直播查询 / 关注 / 开播通知，输入【抖音直播+抖音号】";

  protected override string Prefix => "抖音";
  protected override TimeSpan Interval => TimeSpan.FromMinutes(2);

  private static readonly Regex ScriptRegex = ScriptR();

  private static readonly Regex KeyRegex = KeyR();

  public override async Task<(List<PluginMessage> messages, bool isLive)> CheckLiveAsync(string uid, HttpClient http)
  {
    var msg = new MessageBuild();
    using var info = await GetRoomInfoAsync(uid, http);
    if (info is null) return (msg.Text("暂未获取到直播间信息").Build(), false);

    var root = info.RootElement;
    if (!root.TryGetProperty("room", out var room) ||
        !root.TryGetProperty("anchor", out var anchor))
      return (msg.Text("暂未获取到直播间信息").Build(), false);

    var nickname = ReadString(anchor, "nickname");
    if (ReadInt(room, "status") != 2)
      return (msg.Text(nickname + "暂未开播").Build(), false);

    msg.Text("主播：" + nickname);
    msg.Text("标题：" + ReadString(room, "title"));
    msg.Markdown("连接：<https://live.douyin.com/" + uid + ">");
    if (room.TryGetProperty("cover", out var cover) &&
        cover.TryGetProperty("url_list", out var urls) &&
        urls.ValueKind == JsonValueKind.Array && urls.GetArrayLength() > 0)
      msg.Image(urls[0].GetString() ?? "", PlgMsgSupType.Url);
    return (msg.Build(), true);
  }

  /// <summary>
  /// 解析抖音直播间页面里的 self.__pace_f.push 数据，取出 state.roomStore.roomInfo。
  /// 沿用的是旧插件的解析思路：找到含 roomInfo 的 nonce script，取数组第 2 项拼成对象。
  /// </summary>
  private static async Task<JsonDocument?> GetRoomInfoAsync(string uid, HttpClient http)
  {
    var url = "https://live.douyin.com/" + Uri.EscapeDataString(uid);
    // 不带 UA 时抖音会返回空页面，必须带浏览器标识
    using var request = new HttpRequestMessage(HttpMethod.Get, url);
    request.Headers.UserAgent.ParseAdd(
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    using var response = await http.SendAsync(request);
    var html = await response.Content.ReadAsStringAsync();

    foreach (Match script in ScriptRegex.Matches(html))
    {
      var text = script.Groups[1].Value;
      if (string.IsNullOrWhiteSpace(text) || !text.Contains("roomInfo", StringComparison.Ordinal)) continue;
      var keyMatch = KeyRegex.Match(text);
      if (!keyMatch.Success) continue;

      try
      {
        var json = text.Replace("self.__pace_f.push(", "").Replace(@"\n", "");
        if (json.Length < 2) continue;
        json = json[..^1];

        using var arr = JsonDocument.Parse(json);
        if (arr.RootElement.ValueKind != JsonValueKind.Array || arr.RootElement.GetArrayLength() <= 1) continue;
        var part = arr.RootElement[1].GetString();
        if (string.IsNullOrWhiteSpace(part)) continue;

        var key = keyMatch.Groups[1].Value;
        // 抖音 RSC 片段的顶层键不带引号（形如 d:[...]）。
        // Newtonsoft.Json 宽松解析可以直接吃，System.Text.Json 严格模式会抛异常，先补上双引号。
        var normalized = part.StartsWith(key, StringComparison.Ordinal)
          ? "\"" + key + "\"" + part[key.Length..]
          : "\"" + key + "\":" + part;
        using var obj = JsonDocument.Parse("{" + normalized + "}");
        // 页面里的键有时是单字母（旧插件取匹配串首字符），两种都兼容
        if (!obj.RootElement.TryGetProperty(key, out JsonElement list) &&
            !obj.RootElement.TryGetProperty(key[..1], out list)) continue;
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() < 4) continue;

        var state = list[3];
        if (!state.TryGetProperty("state", out var s) ||
            !s.TryGetProperty("roomStore", out var store) ||
            !store.TryGetProperty("roomInfo", out var roomInfo)) continue;

        return JsonDocument.Parse(roomInfo.GetRawText());
      }
      catch
      {
        // 该 script 结构不符合预期时继续尝试下一个
      }
    }
    return null;
  }

  [GeneratedRegex(@"<script[^>]*\bnonce\b[^>]*>([\s\S]*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Compiled, "zh-CN")]
  private static partial Regex ScriptR();
  [GeneratedRegex(@"\b([a-z]+):\[", RegexOptions.Compiled)]
  private static partial Regex KeyR();
}
