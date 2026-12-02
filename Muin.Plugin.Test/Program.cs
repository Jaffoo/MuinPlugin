using Muin.Plugin.Hosting;

var pluginManager = new PluginManager();
pluginManager.Load();
foreach (var item in pluginManager.Plugins)
{
  Console.WriteLine($"插件[{item.Name}]加载成功");
}
foreach (var item in pluginManager.Tasks)
{
  Console.WriteLine($"插件[{item.PluginKey}]任务{item.TaskKey}加载成功");
}

var list = pluginManager.Invoke("");

foreach (var item in list)
{
  foreach (var msg in item.Messages)
  {
    Console.WriteLine($"插件[{item.PluginKey}]返回消息[{msg.Type.ToString()}]-[{msg.SupType.ToString()}]：" + msg.Content);
  }
}

while (true)
{
  await Task.Delay(1);
}
