# Muin.Plugin

一个可嵌入任意 .NET 宿主的插件框架。插件以**进程内 DLL** 方式加载，支持生命周期钩子、共享 `HttpClient`、`FluentScheduler` 定时任务、临时禁用/启用，以及可回收程序集上下文（卸载后释放 DLL 文件占用）。

当前目标框架：`net11.0`，NuGet 包：`Muin.Plugin`。

## 目录

- [插件安全说明](#插件安全说明)
- [安装与目录结构](#安装与目录结构)
- [宿主接入](#宿主接入)
- [插件契约](#插件契约)
- [消息与任务模型](#消息与任务模型)
- [编写自己的插件](#编写自己的插件)
- [日志与异常](#日志与异常)

## 插件安全说明

插件以**进程内 DLL** 方式加载，与宿主共享同一进程和权限，可以访问宿主能访问的文件、网络、注册表等资源。项目本身不提供沙箱或权限隔离。

因此，在安装第三方插件前，请务必：

- 确认插件来源可信，优先使用官方仓库或作者公布的版本；
- 审阅插件源码或编译产物的行为，尤其是文件读写、网络访问、进程调用；
- 自行评估风险，恶意插件可以读取、篡改或删除宿主权限范围内的任何数据。

如需运行不可信插件，请自行部署进程隔离或容器化方案。

## 安装与目录结构

### 宿主项目

```xml
<PackageReference Include="Muin.Plugin" Version="0.0.5" />
```

### 插件项目

插件需要引用宿主接口用于编译，但不要把它复制到插件输出目录，否则容易出现契约版本不一致导致的 `TypeLoadException`。

使用 NuGet 包时：

```xml
<ItemGroup>
  <PackageReference Include="Muin.Plugin" Version="0.0.5"
                    ExcludeAssets="runtime" PrivateAssets="all" />
</ItemGroup>
```

在本仓库内用项目引用时，参考 `Muin.Plugin.Plugins`：

```xml
<ItemGroup>
  <ProjectReference Include="..\Muin.Plugin.Hosting\Muin.Plugin.Hosting.csproj"
                    Private="false" />
</ItemGroup>
```

### 默认目录

`PluginManager` 的默认路径如下，均相对 `AppContext.BaseDirectory`：

```text
应用根目录/
├── Muin.Plugin.Hosting.dll        # 由宿主包提供，不要放进插件目录
├── Plugins/                       # 插件 DLL，递归扫描 *.dll
│   ├── MyPlugin.dll
│   └── Dependences/               # 插件第三方依赖 DLL，优先从这里加载
│       └── ThirdParty.dll
├── Plugins/Configs/               # 插件配置：{插件 Name}.json
│   └── MyPlugin.json
└── Plugins/Logs/                  # 日志
    ├── MyPlugin-2026-12.log
    └── PluginManager-2026-12-03.log
```

需要自定义路径时使用构造函数：

```csharp
var manager = new PluginManager(
  pluginPath: "/app/plugins",
  configPath: "/app/plugins/configs",
  logPath: "/app/plugins/logs",
  dependencePath: "/app/plugins/dependences");
```

参数顺序是 `pluginPath`、`configPath`、`logPath`、`dependencePath`，传空字符串则使用默认值。

## 宿主接入

### 加载插件

```csharp
using Muin.Plugin.Hosting;

var manager = new PluginManager();

// 加载插件目录下全部插件
manager.Load();

// 也可只加载指定 Key
manager.Load("hello");
manager.Load(new List<string> { "hello", "douyu" });

Console.WriteLine($"已加载插件：{manager.Count}");
foreach (var plugin in manager.Plugins)
  Console.WriteLine($"{plugin.Key} - {plugin.Name} - {plugin.Version}");
```

扫描规则：

- 递归扫描 `PluginPath` 下所有 `*.dll`；
- 程序集中所有**非抽象、非接口、实现了 `IPlugin`、且有无参构造函数**的类型都会被实例化；
- 一个 DLL 可以包含多个插件；
- `Key` 重复的插件会被跳过；
- `Muin.Plugin.Hosting.dll` 始终复用宿主默认上下文中的版本，插件目录里的同名 DLL 不应存在。

### 执行插件

```csharp
// 广播给所有启用的插件，由插件自己判断是否处理
var results = manager.Invoke("你好");

foreach (var result in results)
{
  // result.PluginKey / result.PluginName 可以知道是谁返回的
  Console.WriteLine($"来自 {result.PluginKey}：");
  foreach (var msg in result.Messages)
    Console.WriteLine($"[{msg.Type}] {msg.Content}");
}

// 只执行指定插件
List<PluginMessage> messages = manager.InvokePlugin("hello", "你好");
```

两者区别：

| 方法 | 返回 | 禁用插件 | 插件异常 |
| --- | --- | --- | --- |
| `Invoke(msg)` | `IReadOnlyList<PluginInvokeResult>`，只包含 `success=true` 的结果 | 跳过 | 记日志，不抛出 |
| `InvokePlugin(key, msg)` | `List<PluginMessage>` | 抛 `InvalidOperationException` | 记日志后重新抛出 |

插件 `Invoke` 返回 `success=false` 表示“这不是我的命令”，宿主收到空结果即可，不应当视为错误。

### 临时禁用与启用

```csharp
manager.Disable("hello");       // 保留实例和任务，但不响应消息、定时任务跳过
manager.IsEnabled("hello");     // false
manager.DisabledKeys;           // 当前禁用 Key 快照

manager.Enable("hello");        // 恢复
```

`Disable` 与 `Stop` 不同：

| 方法 | 行为 |
| --- | --- |
| `Disable(key)` | 仅内存标记，插件仍在内存中，可随时 `Enable` |
| `Stop(key)` | 停止定时任务 → 调用 `OnUnload` → 移出集合 → 卸载程序集，之后需要重新 `Load` 才能使用 |

**禁用状态只存在于内存，重启后默认全部启用。** 如需持久化，宿主自行保存 `DisabledKeys`，启动时调用 `Disable(key)` 恢复。

### 卸载

```csharp
manager.Stop();          // 卸载全部插件
manager.Stop("hello");   // 卸载指定插件

await manager.UnloadAsync();   // 应用退出前：Stop + GC，释放 DLL 文件占用
await manager.DisposeAsync();  // UnloadAsync + 释放共享 HttpClient 连接池
```

### 定时任务管理

插件在 `OnLoad` 中通过 `context.Schedule(...)` 注册任务，管理器统一持有调度器。

```csharp
foreach (var task in manager.Tasks)
  Console.WriteLine($"{task.Identifier} | {task.PluginKey} | {task.TaskKey} | {task.ScheduleExpression}");

var task = manager.GetTask("hello::ping");

manager.PauseTask("hello::ping");    // 暂停调度，保留统计
manager.ResumeTask("hello::ping");   // 恢复
manager.TriggerTask("hello::ping");  // 立即手动执行一次
manager.RemoveTask("hello::ping");   // 停止并移除
```

任务标识格式为 `{PluginKey}::{TaskKey}`，例如 `hello::ping`。

`PluginTaskStatus` 快照字段：

| 字段 | 说明 |
| --- | --- |
| `Identifier` | 全局唯一标识，作为暂停/恢复/移除/立即执行的句柄 |
| `PluginKey` / `TaskKey` | 所属插件与任务键 |
| `Message` | 触发时传给插件 `Invoke` 的消息 |
| `ScheduleExpression` | cron 或 `Every xx` 表达式 |
| `IsRunning` / `IsPaused` | 调度状态 |
| `NextRunTime` | 下次预计执行时间，暂停时为 `null` |
| `LastRunTime` / `LastSuccessTime` | 最近执行/成功时间 |
| `RunCount` / `FailureCount` | 累计执行/失败次数 |
| `LastDuration` | 最近一次耗时 |
| `LastError` | 最近一次错误，成功后清空 |

插件被禁用或卸载后，定时任务触发时会被直接跳过；卸载时会先清除该插件的全部任务。

### 主动推送

定时任务触发时，`Invoke` 的返回值会被管理器丢弃。若任务需要主动发消息给用户/群，插件应调用 `IPluginContext.Push`，宿主负责注入实际发送逻辑：

```csharp
manager.MessageSender = (targetId, targetType, messages) =>
{
  // 这里把 messages 发送到你的 QQ / IM / 其他通道
  Console.WriteLine($"推送给 {targetId}：{messages.Count} 条消息");
  return true; // 仅表示宿主已受理，不代表已送达
};
```

未配置 `MessageSender` 时，`Push` 返回 `false` 并记日志。

## 插件契约

### `IPlugin` 属性

| 属性 | 说明 |
| --- | --- |
| `Key` | 插件唯一标识，管理器按它去重、加载、禁用、执行 |
| `Name` | 插件显示名，同时用于配置文件名和日志文件名，建议也保持唯一 |
| `Version` | 插件版本，写入错误日志 |
| `Author` | 作者 |
| `Desc` | 插件描述 |

### `IPlugin` 方法

| 方法 | 调用时机 | 说明 |
| --- | --- | --- |
| `OnLoad(IPluginContext context)` | 插件加入管理器后 | 初始化资源、注册定时任务。任务注册后立即生效。异常会导致插件回滚卸载 |
| `OnUnload()` | 卸载插件前 | 释放资源。调用时该插件的定时任务已全部停止。异常只记日志，不阻断卸载 |
| `Invoke(string msg, IPluginContext context)` | 普通消息或定时任务触发 | 返回 `(bool success, List<PluginMessage> messages)`。`false` 表示不处理该消息 |

### `IPluginContext`

| 成员 | 说明 |
| --- | --- |
| `ConfigPath` | 插件配置文件路径：`{ConfigPath}/{Name}.json` |
| `HttpClient` | 宿主共享连接池的 `HttpClient`，每次访问返回新实例，超时 30 秒，可安全 `Dispose` |
| `Schedule(taskKey, cronExpression, message)` | 注册 5 段 cron 任务：`分 时 日 月 周` |
| `Schedule(taskKey, TimeSpan interval, message)` | 注册固定间隔任务，`interval` 必须大于 0 |
| `Cancel(taskKey)` | 取消本插件指定任务，返回是否成功 |
| `Tasks` | 本插件任务状态快照 |
| `Push(targetId, targetType, messages)` | 把消息交给宿主主动推送；目标类型见 `PluginTargetType.User` / `PluginTargetType.Group` |

同一 `taskKey` 重复注册会覆盖旧任务。

## 消息与任务模型

### `PluginMessage`

| 属性 | 说明 |
| --- | --- |
| `Type` | 消息主类型，见 `PlgMsgType` |
| `SupType` | 二级类型，图片消息使用，见 `PlgMsgSupType` |
| `Content` | 内容。图片时表示 URL、本地路径或 Base64 字符串 |

枚举：

- `PlgMsgType`：`Text`、`Link`、`Json`、`Xml`、`Html`、`Markdown`、`Image`
- `PlgMsgSupType`：`Url`、`Path`、`Base64`

### `MessageBuild`

链式构建消息：

```csharp
var messages = new MessageBuild()
  .Text("第一行")
  .Markdown("**加粗**")
  .Link("https://example.com")
  .Image("https://example.com/a.png", PlgMsgSupType.Url)
  .Build();
```

可用方法：`Text`、`Link`、`Json`、`Xml`、`Markdown`、`Html`、`Image(url, imgType)`、`Build()`。

### `PluginInvokeResult`

`manager.Invoke(msg)` 的单项结果：

| 属性 | 说明 |
| --- | --- |
| `PluginKey` | 插件唯一标识 |
| `PluginName` | 插件名 |
| `Messages` | 该插件返回的消息列表 |

## 编写自己的插件

### 1. 新建项目

```bash
dotnet new classlib -n HelloPlugin -f net11.0
```

添加包引用，注意排除运行时资产，避免把契约 DLL 复制到插件目录：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Muin.Plugin" Version="0.0.5"
                      ExcludeAssets="runtime" PrivateAssets="all" />
  </ItemGroup>

</Project>
```

### 2. 实现 `IPlugin`

下面示例包含：属性声明、普通消息回复、cron 定时任务、定时主动推送、配置路径读取。

```csharp
using Muin.Plugin.Hosting;

namespace HelloPlugin;

public sealed class HelloPlugin : IPlugin
{
  public string Name { get; set; } = "你好插件";
  public string Key { get; set; } = "hello";
  public string Version { get; set; } = "1.0.0";
  public string Author { get; set; } = "me";
  public string Desc { get; set; } = "回复你好，并每天定时推送";

  private const string TaskKey = "daily";

  public void OnLoad(IPluginContext context)
  {
    // 每天 09:00 触发，message 会原样传给 Invoke
    context.Schedule(TaskKey, "0 9 * * *", "daily-push");

    // 也可用固定间隔：context.Schedule(TaskKey, TimeSpan.FromMinutes(5), "daily-push");
  }

  public void OnUnload()
  {
    // 这里释放自己创建的资源；定时任务由管理器统一停止
  }

  public (bool success, List<PluginMessage> messages) Invoke(
    string msg, IPluginContext context)
  {
    if (msg == "daily-push")
    {
      // 定时任务的返回值会被管理器忽略，需要主动推送
      context.Push("some-user-id", PluginTargetType.User,
        new MessageBuild().Text("早上好").Build());
      return (false, []);
    }

    if (msg == "你好")
      return (true, new MessageBuild().Text("你好，我是 HelloPlugin").Build());

    if (msg == "你好-配置")
    {
      var path = context.ConfigPath;
      var text = File.Exists(path) ? File.ReadAllText(path) : "暂无配置";
      return (true, new MessageBuild().Text(text).Build());
    }

    // 不是本插件的命令：不要回复，避免干扰其他插件
    return (false, []);
  }
}
```

### 3. 网络请求

优先使用 `context.HttpClient`，它复用宿主的 `SocketsHttpHandler` 连接池：

```csharp
using var http = context.HttpClient;
var json = await http.GetStringAsync("https://example.com/api");
```

如需特殊证书、代理或超时配置，请自行创建专用 `HttpClient` 并在 `OnUnload` 中释放。

### 4. 第三方依赖

- 推荐把第三方 DLL 放到宿主 `Plugins/Dependences/` 目录，加载器会优先从那里解析；
- 也可以保留插件自带的 `.deps.json`，加载器会用它解析插件同目录下的依赖；
- 不要把自己编译出的 `Muin.Plugin.Hosting.dll` 放进插件目录。

### 5. 部署与测试

```bash
dotnet build -c Release
```

把生成的 `HelloPlugin.dll` 复制到宿主 `Plugins/` 目录，然后启动宿主：

```csharp
var manager = new PluginManager();
manager.Load();

var results = manager.Invoke("你好");
foreach (var result in results)
  foreach (var msg in result.Messages)
    Console.WriteLine($"{result.PluginKey}: {msg.Content}");
```

看到 `hello: 你好，我是 HelloPlugin` 即表示插件已正常工作。

## 日志与异常

| 场景 | 行为 |
| --- | --- |
| `Invoke` 抛异常 | 记录完整 `e.ToString()` 到 `{Name}-{yyyy-MM}.log`，该插件不出现在 `Invoke` 结果中 |
| `InvokePlugin` 抛异常 | 记录日志后重新抛出给调用方 |
| `OnLoad` 抛异常 | 记录日志，回滚该插件已注册的任务并移出集合 |
| `OnUnload` 抛异常 | 记录日志，不阻断卸载 |
| 定时任务抛异常 | 记录日志并计入 `FailureCount` / `LastError` |
| 程序集加载失败 | 记录到 `PluginManager-{yyyy-MM}.log` |

日志目录默认为 `Plugins/Logs`。如需自定义级别或输出到其他位置，宿主可自行读取配置并调整日志路径。
