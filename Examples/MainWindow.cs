using Microsoft.UI.Xaml;
using Yuai.Source;
using Yuai.Target.WinUI;

namespace YuaiDemoWinUI;

public sealed class MainWindow : Window
{
    private readonly YuaiHost _host;

    public MainWindow()
    {
        Title = "Yuai WinUI 3 Demo";
        var bundle = File.ReadAllBytes("app.ybc");

        var items = new List<Dictionary<string, object>>
        {
            new() { ["id"] = "1", ["title"] = "Compile .yuai to .ybc", ["done"] = true },
            new() { ["id"] = "2", ["title"] = "Drive WinUI 3 from yuai-source-dotnet", ["done"] = false },
        };

        var sources = new Dictionary<string, SourceBinding>
        {
            ["Todos"] = new SourceBinding()
                .Query("list", args =>
                {
                    var q = (args.GetValueOrDefault("filter")?.ToString() ?? "").ToLowerInvariant();
                    return items.Where(i => i["title"].ToString()!.ToLowerInvariant().Contains(q)).ToList();
                })
                .Command("toggle", args =>
                {
                    var id = args.GetValueOrDefault("id")?.ToString();
                    var item = items.FirstOrDefault(i => i["id"].ToString() == id);
                    if (item is not null) item["done"] = !(bool)item["done"];
                    return item;
                })
        };

        _host = new YuaiHost(bundle, new YuaiRoute("/"), WinUiTarget.Default("light", 1280), sources);
        Content = new YuaiRootView(_host);
        Closed += (_, _) => _host.Dispose();
    }
}
