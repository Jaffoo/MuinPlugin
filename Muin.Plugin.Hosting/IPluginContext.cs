namespace Muin.Plugin.Hosting;

/// <summary>
/// 定时任务信息
/// </summary>
/// <param name="PluginKey">所属插件唯一标识</param>
/// <param name="TaskKey">任务键（插件内唯一）</param>
/// <param name="Message">触发时传给插件的消息</param>
/// <param name="Schedule">调度表达式（cron 或间隔）</param>
public sealed record PluginTaskInfo(
  string PluginKey,
  string TaskKey,
  string Message,
  string Schedule);

/// <summary>
/// 定时任务运行时状态（只读数据快照，可安全序列化与缓存，不持有调度器引用）
/// </summary>
/// <param name="Identifier">任务全局唯一标识，作为暂停/恢复/移除/立即执行的句柄</param>
/// <param name="PluginKey">所属插件唯一标识</param>
/// <param name="TaskKey">任务键（插件内唯一）</param>
/// <param name="Message">触发时传给插件的消息</param>
/// <param name="ScheduleExpression">调度表达式（cron 或间隔）</param>
/// <param name="IsRunning">调度是否正在运行（暂停后为 false）</param>
/// <param name="NextRunTime">下次预计执行时间（暂停时为 null）</param>
/// <param name="LastRunTime">最后一次实际执行结束时间（含手动触发）</param>
/// <param name="LastSuccessTime">最后一次执行成功的时间</param>
/// <param name="RunCount">累计执行次数</param>
/// <param name="FailureCount">累计失败次数</param>
/// <param name="LastDuration">最后一次执行耗时</param>
/// <param name="LastError">最近一次执行失败的错误信息；成功后清空</param>
public sealed record PluginTaskStatus(
  string Identifier,
  string PluginKey,
  string TaskKey,
  string Message,
  string ScheduleExpression,
  bool IsRunning,
  DateTimeOffset? NextRunTime,
  DateTimeOffset? LastRunTime,
  DateTimeOffset? LastSuccessTime,
  long RunCount,
  long FailureCount,
  TimeSpan? LastDuration,
  string? LastError)
{
  /// <summary>是否已暂停（调度未运行）</summary>
  public bool IsPaused => !IsRunning;
}

/// <summary>
/// 主动推送的目标类型。框架不绑定具体平台，由宿主映射到自己的会话类型。
/// </summary>
public enum PluginTargetType
{
  /// <summary>单聊 / 用户</summary>
  User,

  /// <summary>群</summary>
  Group
}

/// <summary>
/// 插件上下文。插件通过它访问配置路径、注册/取消定时任务，
/// 以及把定时任务产生的消息主动推送给宿主。
/// </summary>
public interface IPluginContext
{
  /// <summary>
  /// 插件配置文件路径
  /// </summary>
  string ConfigPath { get; }

  /// <summary>
  /// 日志路径
  /// </summary>
  string LogPath { get; }

  /// <summary>
  /// 宿主提供的共享 HttpClient。每次访问返回一个新实例，底层连接池由管理器统一持有。
  /// </summary>
  /// <remarks>
  /// 可自行 Dispose 而不影响其他插件；如需特殊配置（证书、超时等）请自行创建专用实例。
  /// </remarks>
  HttpClient HttpClient { get; }

  /// <summary>
  /// 注册 cron 定时任务。同一 taskKey 重复注册会覆盖旧任务。
  /// </summary>
  /// <param name="taskKey">任务键（插件内唯一）</param>
  /// <param name="cronExpression">cron 表达式（5 段：分 时 日 月 周）</param>
  /// <param name="message">触发时传给 <see cref="IPlugin.Invoke(string, IPluginContext)"/> 的消息</param>
  /// <returns>任务唯一标识</returns>
  string Schedule(string taskKey, string cronExpression, string message);

  /// <summary>
  /// 注册固定间隔定时任务。同一 taskKey 重复注册会覆盖旧任务。
  /// </summary>
  /// <param name="taskKey">任务键（插件内唯一）</param>
  /// <param name="interval">执行间隔</param>
  /// <param name="message">触发时传给插件的消息</param>
  /// <returns>任务唯一标识</returns>
  string Schedule(string taskKey, TimeSpan interval, string message);

  /// <summary>
  /// 取消本插件的指定定时任务
  /// </summary>
  /// <param name="taskKey">任务键</param>
  /// <returns>是否成功取消</returns>
  bool Cancel(string taskKey);

  /// <summary>
  /// 本插件已注册的定时任务状态列表（只读快照，含运行状态与执行统计）
  /// </summary>
  IReadOnlyList<PluginTaskStatus> Tasks { get; }

  /// <summary>
  /// 主动推送消息：供定时任务等非用户消息触发的场景使用。
  /// 插件只负责声明目标与内容，真正的发送由宿主完成。
  /// </summary>
  /// <param name="targetId">推送目标标识，由宿主解释（如用户 / 群 OpenId）</param>
  /// <param name="targetType">目标类型</param>
  /// <param name="messages">消息列表</param>
  /// <returns>
  /// 宿主是否已受理。返回 true 仅表示已进入宿主的发送队列，不代表消息已送达；
  /// 宿主未配置推送通道或处理异常时返回 false。
  /// </returns>
  bool Push(string targetId, PluginTargetType targetType, IReadOnlyList<PluginMessage> messages);
}
