using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;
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
        Loaded += (_, _) => _host.SnapshotChanged += OnSnapshotChanged;
        Unloaded += (_, _) => _host.SnapshotChanged -= OnSnapshotChanged;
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
            "Heading" or "h1" or "h2" or "h3" => CreateTextBlock(node.InlineText(), style, defaultSize: 22, defaultBold: true, isCode: false),
            "Text" or "p" or "Span" or "span" or "Code" or "code" => CreateTextBlock(node.InlineText(), style, defaultSize: 14, defaultBold: false, isCode: tag is "Code" or "code"),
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

    private static TextBlock CreateTextBlock(
        string text,
        Dictionary<string, string> style,
        double defaultSize,
        bool defaultBold,
        bool isCode
    )
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = ParsePx(style.GetValueOrDefault("font-size")) ?? defaultSize,
            TextWrapping = style.GetValueOrDefault("white-space") == "nowrap"
                ? TextWrapping.NoWrap
                : TextWrapping.Wrap,
        };
        var fw = style.GetValueOrDefault("font-weight")?.ToLowerInvariant();
        tb.FontWeight = fw switch
        {
            "bold" or "700" => FontWeights.Bold,
            "600" or "semibold" => FontWeights.SemiBold,
            "500" or "medium" => FontWeights.Medium,
            "300" or "light" => FontWeights.Light,
            "normal" or "400" => FontWeights.Normal,
            _ => defaultBold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        if (style.GetValueOrDefault("font-style")?.Equals("italic", StringComparison.OrdinalIgnoreCase) == true)
        {
            tb.FontStyle = FontStyle.Italic;
        }
        var fam = style.GetValueOrDefault("font-family");
        if (isCode || fam is "mono" or "monospace")
        {
            tb.FontFamily = new FontFamily("Cascadia Code, Consolas");
        }
        else if (!string.IsNullOrWhiteSpace(fam))
        {
            tb.FontFamily = new FontFamily(fam);
        }
        if (ParseBrush(style.GetValueOrDefault("color")) is { } fg)
        {
            tb.Foreground = fg;
        }
        if (ParsePx(style.GetValueOrDefault("line-height")) is double lh)
        {
            tb.LineHeight = lh;
            tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
        tb.TextAlignment = style.GetValueOrDefault("text-align")?.ToLowerInvariant() switch
        {
            "center" => TextAlignment.Center,
            "right" or "end" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => TextAlignment.Left,
        };
        var dec = style.GetValueOrDefault("text-decoration")?.ToLowerInvariant() ?? "";
        if (dec.Contains("underline")) tb.TextDecorations |= TextDecorations.Underline;
        if (dec.Contains("line-through")) tb.TextDecorations |= TextDecorations.Strikethrough;
        if (style.GetValueOrDefault("text-overflow") == "ellipsis") tb.TextTrimming = TextTrimming.CharacterEllipsis;
        if (int.TryParse(style.GetValueOrDefault("max-lines"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxLines) && maxLines > 0)
        {
            tb.MaxLines = maxLines;
        }
        return tb;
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
        if (style.GetValueOrDefault("display") == "none")
        {
            el.Visibility = Visibility.Collapsed;
        }
        else if (style.GetValueOrDefault("visibility") == "hidden")
        {
            el.Opacity = 0;
            el.IsHitTestVisible = false;
        }
        if (ParsePx(style.GetValueOrDefault("width")) is double w) el.Width = w;
        if (ParsePx(style.GetValueOrDefault("height")) is double h) el.Height = h;
        if (ParsePx(style.GetValueOrDefault("min-width")) is double minW) el.MinWidth = minW;
        if (ParsePx(style.GetValueOrDefault("min-height")) is double minH) el.MinHeight = minH;
        if (ParsePx(style.GetValueOrDefault("max-width")) is double maxW) el.MaxWidth = maxW;
        if (ParsePx(style.GetValueOrDefault("max-height")) is double maxH) el.MaxHeight = maxH;
        if (ParseThickness(style, "margin") is Thickness m) el.Margin = m;
        if (double.TryParse(style.GetValueOrDefault("opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var op))
        {
            el.Opacity = Math.Clamp(op, 0.0, 1.0);
        }
        if (int.TryParse(style.GetValueOrDefault("z-index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
        {
            Canvas.SetZIndex(el, z);
        }
        if (ParseThickness(style, "padding") is Thickness p)
        {
            if (el is Control ctrl) ctrl.Padding = p;
            else if (el is StackPanel sp) sp.Padding = p;
            else if (el is Border bd) bd.Padding = p;
        }
        if (ParseBrush(style.GetValueOrDefault("background")) is { } bg)
        {
            if (el is Panel panel) panel.Background = bg;
            else if (el is Control ctrl) ctrl.Background = bg;
            else if (el is Border bd) bd.Background = bg;
        }
        if (ParsePx(style.GetValueOrDefault("corner-radius") ?? style.GetValueOrDefault("border-radius")) is double cr)
        {
            var radius = new CornerRadius(cr);
            if (el is Control ctrl) ctrl.CornerRadius = radius;
            else if (el is StackPanel sp) sp.CornerRadius = radius;
            else if (el is Border bd) bd.CornerRadius = radius;
        }
        if (attrs.TryGetValue("tooltip", out var tip) && !string.IsNullOrEmpty(tip))
        {
            ToolTipService.SetToolTip(el, tip);
        }
    }

    private static Thickness? ParseThickness(Dictionary<string, string> style, string prefix)
    {
        var baseVal = ParsePx(style.GetValueOrDefault(prefix));
        var top = ParsePx(style.GetValueOrDefault($"{prefix}-top")) ?? baseVal;
        var right = ParsePx(style.GetValueOrDefault($"{prefix}-right")) ?? baseVal;
        var bottom = ParsePx(style.GetValueOrDefault($"{prefix}-bottom")) ?? baseVal;
        var left = ParsePx(style.GetValueOrDefault($"{prefix}-left")) ?? baseVal;
        if (top is null && right is null && bottom is null && left is null) return null;
        return new Thickness(left ?? 0, top ?? 0, right ?? 0, bottom ?? 0);
    }

    private static double? ParsePx(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.EndsWith("rem", StringComparison.OrdinalIgnoreCase) && double.TryParse(s[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out var rem))
            return rem * 16.0;
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase) && double.TryParse(s[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var px))
            return px;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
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
