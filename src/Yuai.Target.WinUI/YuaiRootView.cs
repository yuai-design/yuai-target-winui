using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Yuai.Source;

namespace Yuai.Target.WinUI;

public delegate FrameworkElement WinUiWidgetFactory(
    YuaiHost host,
    YuaiNode node,
    IReadOnlyDictionary<string, string> styles
);

public static class WinUiTarget
{
    public static YuaiTarget Default(string scheme = "light", uint width = 1280) => new(
        "winui",
        "desktop",
        scheme,
        width,
        new[] { "hover", "pointer", "rich_layout", "mica", "acrylic", "native_tooltips", "keybindings", "fluent" }
    );
}

/// <summary>
/// Native WinUI 3 (Fluent Design) UserControl rendering a live `YuaiHost` tree.
/// </summary>
public sealed class YuaiRootView : UserControl
{
    private readonly YuaiHost _host;
    private readonly StackPanel _rootPanel;
    private readonly Dictionary<string, WinUiWidgetFactory> _widgets = new();

    public YuaiRootView(YuaiHost host)
    {
        _host = host;
        _rootPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8
        };
        Content = _rootPanel;
        _host.SnapshotChanged += OnSnapshotChanged;
        Render(_host.CurrentSnapshot);
    }

    public YuaiRootView RegisterWidget(string name, WinUiWidgetFactory factory)
    {
        _widgets[name] = factory;
        return this;
    }

    private void OnSnapshotChanged(TreeSnapshot snapshot)
    {
        if (DispatcherQueue is { } dq && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(() => Render(snapshot));
        }
        else
        {
            Render(snapshot);
        }
    }

    public void Render(TreeSnapshot snapshot)
    {
        _rootPanel.Children.Clear();
        foreach (var node in snapshot.Nodes)
        {
            _rootPanel.Children.Add(BuildElement(snapshot, node));
        }
    }

    private FrameworkElement BuildElement(TreeSnapshot snapshot, YuaiNode node)
    {
        if (node.IsText)
        {
            return new TextBlock { Text = node.Text ?? "", TextWrapping = TextWrapping.Wrap };
        }

        var tag = node.Tag ?? "Box";
        var style = snapshot.ResolveStyles(node);

        if (_widgets.TryGetValue(tag, out var custom))
        {
            return custom(_host, node, style);
        }

        var nodeId = node.Id;
        FrameworkElement el = tag switch
        {
            "Heading" or "h1" or "h2" or "h3" => new TextBlock
            {
                Text = node.InlineText(),
                FontSize = ParsePx(style.GetValueOrDefault("font-size")) ?? 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = ParseBrush(style.GetValueOrDefault("color")),
                TextWrapping = TextWrapping.Wrap
            },
            "Text" or "p" or "Span" or "span" or "Code" or "code" => new TextBlock
            {
                Text = node.InlineText(),
                FontSize = ParsePx(style.GetValueOrDefault("font-size")) ?? 14,
                FontWeight = style.GetValueOrDefault("font-weight") is "bold" or "700"
                    ? FontWeights.Bold
                    : FontWeights.Normal,
                FontFamily = tag is "Code" or "code" || style.GetValueOrDefault("font-family") == "mono"
                    ? new FontFamily("Cascadia Code, Consolas")
                    : null,
                Foreground = ParseBrush(style.GetValueOrDefault("color")),
                TextWrapping = TextWrapping.Wrap
            },
            "Button" or "button" => CreateButton(nodeId, node),
            "Input" or "input" => CreateTextBox(nodeId, node),
            "Checkbox" => CreateCheckBox(nodeId, node),
            "Toggle" => CreateToggleSwitch(nodeId, node),
            "Spacer" => new Border { MinWidth = 8, MinHeight = 8 },
            "Row" => CreatePanel(snapshot, node, style, Orientation.Horizontal),
            "Item" or "li" => CreateItem(snapshot, node, style),
            _ => CreatePanel(snapshot, node, style, Orientation.Vertical)
        };

        ApplyCommonStyles(el, style, node.Attrs);
        return el;
    }

    private Button CreateButton(uint nodeId, YuaiNode node)
    {
        var btn = new Button
        {
            Content = node.InlineText(),
            IsEnabled = !node.Attrs.TryGetValue("disabled", out var d) || d == "false"
        };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private TextBox CreateTextBox(uint nodeId, YuaiNode node)
    {
        var tb = new TextBox
        {
            Text = node.Attrs.GetValueOrDefault("value") ?? "",
            PlaceholderText = node.Attrs.GetValueOrDefault("placeholder") ?? ""
        };
        tb.TextChanged += (s, _) =>
        {
            if (s is TextBox box && box.Text != (node.Attrs.GetValueOrDefault("value") ?? ""))
            {
                _host.SendUserEvent(nodeId, "input", box.Text);
            }
        };
        return tb;
    }

    private CheckBox CreateCheckBox(uint nodeId, YuaiNode node)
    {
        var cb = new CheckBox
        {
            IsChecked = node.Attrs.GetValueOrDefault("checked") == "true"
        };
        cb.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as CheckBox)?.IsChecked == true);
        return cb;
    }

    private ToggleSwitch CreateToggleSwitch(uint nodeId, YuaiNode node)
    {
        var sw = new ToggleSwitch
        {
            IsOn = node.Attrs.GetValueOrDefault("checked") == "true"
        };
        sw.Toggled += (s, _) => _host.SendUserEvent(nodeId, "change", (s as ToggleSwitch)?.IsOn == true);
        return sw;
    }

    private FrameworkElement CreateItem(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(ParsePx(style.GetValueOrDefault("corner-radius") ?? style.GetValueOrDefault("border-radius")) ?? 8),
            Padding = new Thickness(12, 8, 12, 8),
            Background = ParseBrush(style.GetValueOrDefault("background")) ?? new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
            Child = CreatePanel(snapshot, node, style, Orientation.Horizontal)
        };
        if (node.HasEvent("click"))
        {
            var id = node.Id;
            border.Tapped += (_, _) => _host.SendUserEvent(id, "click");
        }
        return border;
    }

    private StackPanel CreatePanel(
        TreeSnapshot snapshot,
        YuaiNode node,
        Dictionary<string, string> style,
        Orientation orientation
    )
    {
        var panel = new StackPanel
        {
            Orientation = orientation,
            Spacing = ParsePx(style.GetValueOrDefault("gap")) ?? 8
        };
        foreach (var child in node.Children)
        {
            panel.Children.Add(BuildElement(snapshot, child));
        }
        return panel;
    }

    private static void ApplyCommonStyles(
        FrameworkElement el,
        Dictionary<string, string> style,
        Dictionary<string, string> attrs
    )
    {
        if (ParsePx(style.GetValueOrDefault("width")) is double w) el.Width = w;
        if (ParsePx(style.GetValueOrDefault("height")) is double h) el.Height = h;
        if (ParsePx(style.GetValueOrDefault("margin")) is double m) el.Margin = new Thickness(m);
        if (double.TryParse(style.GetValueOrDefault("opacity"), out var op)) el.Opacity = op;
        if (el is Control ctrl && ParsePx(style.GetValueOrDefault("padding")) is double p)
        {
            ctrl.Padding = new Thickness(p);
        }
        if (attrs.TryGetValue("tooltip", out var tip) && !string.IsNullOrEmpty(tip))
        {
            ToolTipService.SetToolTip(el, tip);
        }
    }

    private static double? ParsePx(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.EndsWith("rem", StringComparison.OrdinalIgnoreCase) && double.TryParse(s[..^3], out var rem))
            return rem * 16.0;
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase) && double.TryParse(s[..^2], out var px))
            return px;
        return double.TryParse(s, out var v) ? v : null;
    }

    private static SolidColorBrush? ParseBrush(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith('#'))
        {
            var hex = s[1..];
            if (hex.Length == 6 &&
                byte.TryParse(hex[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
                byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
                byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                return new SolidColorBrush(Color.FromArgb(255, r, g, b));
            }
        }
        return s.ToLowerInvariant() switch
        {
            "white" => new SolidColorBrush(Colors.White),
            "black" => new SolidColorBrush(Colors.Black),
            "red" => new SolidColorBrush(Colors.Crimson),
            "green" => new SolidColorBrush(Colors.SeaGreen),
            "blue" => new SolidColorBrush(Colors.DodgerBlue),
            "gray" or "grey" => new SolidColorBrush(Colors.SlateGray),
            _ => null
        };
    }
}
