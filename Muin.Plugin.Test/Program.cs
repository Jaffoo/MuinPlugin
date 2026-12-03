using LiveNotify;
using Muin.Plugin.Hosting;
var dyin = new DouYinPlugin();
var (messages, isLive) = await dyin.CheckLiveAsync("miduzzz", new HttpClient());

Console.WriteLine(messages.Count);
while (true)
{
  await Task.Delay(1);
}
