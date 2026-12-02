using Muin.Plugin.Hosting;

var root = Path.Combine(AppContext.BaseDirectory, "verify-run");
var plugins = Path.Combine(root, "Plugins");
var configs = Path.Combine(root, "Configs");
var logs = Path.Combine(root, "Logs");
var deps = Path.Combine(root, "Dependences");
Directory.CreateDirectory(plugins);

// 由外部脚本预先把 SamplePlugin.dll 复制到 plugins 目录
var dll = Path.Combine(plugins, "SamplePlugin.dll");
if (!File.Exists(dll)) throw new FileNotFoundException("SamplePlugin.dll not found", dll);

var manager = new PluginManager(plugins, configs, logs, deps);
manager.Load();
if (manager.Count != 1) throw new Exception($"Load failed: count={manager.Count}");

manager.Load("sample.echo");
if (manager.Count != 1) throw new Exception($"Duplicate load: count={manager.Count}");

manager.Invoke("hello", "/echo");
var called = Path.Combine(configs, "Echo.called");
if (!File.Exists(called) || File.ReadAllText(called) != "hello")
  throw new Exception("Invoke with command filter failed");

manager.InvokePlugin("sample.echo", "direct");
if (File.ReadAllText(called) != "direct") throw new Exception("InvokePlugin failed");

manager.Stop("sample.echo");
if (manager.Count != 0) throw new Exception($"Stop(key) failed: count={manager.Count}");

// 重新加载验证 DLL 句柄已被释放
manager.Load();
if (manager.Count != 1) throw new Exception($"Reload failed: count={manager.Count}");

await manager.UnloadAsync();
if (manager.Count != 0) throw new Exception($"UnloadAsync failed: count={manager.Count}");

Console.WriteLine("VERIFY_OK");
