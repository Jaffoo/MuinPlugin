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
/// 插件上下文。插件通过它访问配置路径并注册/取消定时任务，
/// 定时任务的调度与执行由 <see cref="PluginManager"/> 负责。
/// </summary>
public interface IPluginContext
{
  /// <summary>
  /// 插件配置文件路径
  /// </summary>
  string ConfigPath { get; }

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
  /// 本插件已注册的定时任务列表
  /// </summary>
  IReadOnlyList<PluginTaskInfo> Tasks { get; }
}
