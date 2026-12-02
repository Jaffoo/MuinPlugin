using Muin.Plugin.Hosting;

namespace SamplePlugin;

public sealed class EchoPlugin : IPlugin
{
  public string Name { get; set; } = "Echo";
  public string Key { get; set; } = "sample.echo";
  public string Version { get; set; } = "1.0.0";
  public string Author { get; set; } = "verify";
  public string Command { get; set; } = "/echo";

  public List<PluginMessage> Invoke(string msg, string configPath)
  {
    File.WriteAllText(Path.ChangeExtension(configPath, ".called"), msg);
    return [new PluginMessage { Success = true, Type = PlgMsgType.Text, Content = $"echo:{msg}" }];
  }
}
