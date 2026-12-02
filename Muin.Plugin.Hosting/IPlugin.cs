namespace Muin.Plugin.Hosting;

/// <summary>
/// 插件接口
/// </summary>
/// <remarks>
/// 插件在宿主进程内加载，拥有与宿主相同的权限。仅在可信来源下安装插件。
/// </remarks>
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
  /// 执行插件的命令（例如 /help 更新）
  /// </summary>
  string Command { get; set; }

  /// <summary>
  /// 插件描述
  /// </summary>
  string Desc { get; set; }

  /// <summary>
  /// 插件加载完成后调用：初始化资源、注册定时任务
  /// </summary>
  /// <param name="context">插件上下文：配置路径、定时任务注册/取消</param>
  /// <remarks>此时插件已加入管理器，任务注册后立即生效。异常会导致插件回滚卸载。</remarks>
  void OnLoad(IPluginContext context);

  /// <summary>
  /// 插件卸载前调用：释放资源
  /// </summary>
  /// <remarks>调用时该插件的定时任务已全部停止。异常只记日志，不影响卸载。</remarks>
  void OnUnload();

  /// <summary>
  /// 插件接收并处理
  /// </summary>
  /// <param name="msg">消息</param>
  /// <param name="context">插件上下文：配置路径、定时任务注册/取消</param>
  /// <returns></returns>
  (bool success, List<PluginMessage> messages) Invoke(string msg, IPluginContext context);
}
