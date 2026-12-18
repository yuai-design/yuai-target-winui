using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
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
            Spacing = 0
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
            return new TextBlock { Text = node.Text ?? "" };
        }

        var rawTag = node.Tag ?? "StackPanel";
        var style = snapshot.ResolveStyles(node);

        if (_widgets.TryGetValue(rawTag, out var custom))
        {
            return custom(_host, node, style);
        }

        var tag = rawTag.StartsWith("winui::", StringComparison.Ordinal) ? rawTag[7..] : rawTag;
        var nodeId = node.Id;

        FrameworkElement el = tag switch
        {
            // --- Layout & Panels ---
            "Grid" => CreateGrid(snapshot, node),
            "StackPanel" => CreatePanel(
                snapshot,
                node,
                style,
                ParseOrientation(node.Attrs.GetValueOrDefault("orientation"), Orientation.Vertical)
            ),
            "RelativePanel" => CreateRelativePanel(snapshot, node),
            "Canvas" => CreateCanvas(snapshot, node),
            "VariableSizedWrapGrid" => CreateVariableSizedWrapGrid(snapshot, node),
            "Border" => new Border { Child = BuildSingleOrPanel(snapshot, node, style) },
            "ScrollViewer" => new ScrollViewer { Content = BuildSingleOrPanel(snapshot, node, style) },
            "Viewbox" => new Viewbox { Child = BuildSingleOrPanel(snapshot, node, style) },
            "SplitView" => CreateSplitView(snapshot, node, style),
            "TwoPaneView" => CreateTwoPaneView(snapshot, node),

            // --- Navigation & Chrome ---
            "NavigationView" => CreateNavigationView(snapshot, node, style),
            "NavigationViewItem" => CreateNavigationViewItem(nodeId, node),
            "NavigationViewItemHeader" => new NavigationViewItemHeader
            {
                Content = AttrOrText(node, "content")
            },
            "NavigationViewItemSeparator" => new NavigationViewItemSeparator(),
            "TabView" => CreateTabView(snapshot, node),
            "TabViewItem" => new TabViewItem
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? "",
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "Pivot" => CreatePivot(snapshot, node),
            "PivotItem" => new PivotItem
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? "",
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "Expander" => new Expander
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? "",
                IsExpanded = ParseBool(node.Attrs.GetValueOrDefault("isExpanded")) ?? false,
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "BreadcrumbBar" => new BreadcrumbBar
            {
                ItemsSource = ParseStringList(node.Attrs.GetValueOrDefault("items"))
            },
            "TitleBar" => CreateTitleBar(snapshot, node, style),
            "SelectorBar" => CreateSelectorBar(snapshot, node),
            "SelectorBarItem" => new SelectorBarItem
            {
                Text = AttrOrText(node, "text")
            },
            "PipsPager" => new PipsPager
            {
                NumberOfPages = ParseInt(node.Attrs.GetValueOrDefault("numberOfPages")) ?? 0,
                SelectedPageIndex = ParseInt(node.Attrs.GetValueOrDefault("selectedPageIndex")) ?? 0
            },

            // --- Commands & Menus ---
            "CommandBar" => CreateCommandBar(snapshot, node),
            "CommandBarFlyout" => CreatePanel(snapshot, node, style, Orientation.Horizontal),
            "AppBarButton" => CreateAppBarButton(nodeId, node),
            "AppBarToggleButton" => CreateAppBarToggleButton(nodeId, node),
            "AppBarSeparator" => new AppBarSeparator(),
            "MenuBar" => CreateMenuBar(snapshot, node),
            "MenuBarItem" => new MenuBarItem
            {
                Title = AttrOrText(node, "title")
            },
            "MenuFlyout" => CreatePanel(snapshot, node, style, Orientation.Vertical),
            "MenuFlyoutItem" => CreateMenuFlyoutItem(nodeId, node),
            "MenuFlyoutSubItem" => new MenuFlyoutSubItem
            {
                Text = AttrOrText(node, "text")
            },
            "MenuFlyoutSeparator" => new MenuFlyoutSeparator(),
            "ToggleMenuFlyoutItem" => CreateToggleMenuFlyoutItem(nodeId, node),
            "RadioMenuFlyoutItem" => CreateRadioMenuFlyoutItem(nodeId, node),

            // --- Text, Media, Icons & Badges ---
            "TextBlock" => CreateTextBlock(AttrOrText(node, "text"), style, isCode: false),
            "RichTextBlock" => CreateRichTextBlock(node),
            "Image" => CreateImage(node),
            "PersonPicture" => new PersonPicture
            {
                DisplayName = node.Attrs.GetValueOrDefault("displayName") ?? "",
                Initials = node.Attrs.GetValueOrDefault("initials") ?? ""
            },
            "FontIcon" => new FontIcon
            {
                Glyph = node.Attrs.GetValueOrDefault("glyph") ?? ""
            },
            "SymbolIcon" => CreateSymbolIcon(node),
            "PathIcon" => new PathIcon(),
            "BitmapIcon" => new BitmapIcon(),
            "AnimatedIcon" => new AnimatedIcon(),
            "AnimatedVisualPlayer" => new AnimatedVisualPlayer(),
            "InfoBadge" => new InfoBadge
            {
                Value = ParseInt(node.Attrs.GetValueOrDefault("value")) ?? -1
            },

            // --- Buttons, Toggles & Value Controls ---
            "Button" or "button" => CreateButton(nodeId, node),
            "HyperlinkButton" => CreateHyperlinkButton(nodeId, node),
            "RepeatButton" => CreateRepeatButton(nodeId, node),
            "ToggleButton" => CreateToggleButton(nodeId, node),
            "DropDownButton" => CreateDropDownButton(nodeId, node),
            "SplitButton" => CreateSplitButton(nodeId, node),
            "ToggleSplitButton" => CreateToggleSplitButton(nodeId, node),
            "CheckBox" or "Checkbox" => CreateCheckBox(nodeId, node),
            "RadioButton" => CreateRadioButton(nodeId, node),
            "RadioButtons" => CreateRadioButtons(snapshot, node),
            "ToggleSwitch" or "Toggle" => CreateToggleSwitch(nodeId, node),
            "Slider" => CreateSlider(nodeId, node),
            "RatingControl" => CreateRatingControl(nodeId, node),

            // --- Text & Date/Time/Color Inputs ---
            "TextBox" or "Input" or "input" => CreateTextBox(nodeId, node),
            "PasswordBox" => CreatePasswordBox(nodeId, node),
            "AutoSuggestBox" => CreateAutoSuggestBox(nodeId, node),
            "NumberBox" => CreateNumberBox(nodeId, node),
            "RichEditBox" => new RichEditBox
            {
                PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? ""
            },
            "ComboBox" => CreateComboBox(nodeId, node),
            "CalendarDatePicker" => new CalendarDatePicker
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? "",
                PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? ""
            },
            "CalendarView" => new CalendarView(),
            "DatePicker" => new DatePicker
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? ""
            },
            "TimePicker" => new TimePicker
            {
                Header = node.Attrs.GetValueOrDefault("header") ?? ""
            },
            "ColorPicker" => new ColorPicker(),

            // --- Collections & Lists ---
            "ListView" => CreateItemsControl(new ListView(), snapshot, node),
            "GridView" => CreateItemsControl(new GridView(), snapshot, node),
            "TreeView" => CreateTreeView(snapshot, node),
            "TreeViewItem" => new TreeViewItem
            {
                Content = AttrOrText(node, "content"),
                IsExpanded = ParseBool(node.Attrs.GetValueOrDefault("isExpanded")) ?? false
            },
            "ItemsRepeater" => CreatePanel(
                snapshot,
                node,
                style,
                ParseOrientation(node.Attrs.GetValueOrDefault("orientation"), Orientation.Vertical)
            ),
            "ItemsView" => new ItemsView(),
            "FlipView" => CreateItemsControl(new FlipView(), snapshot, node),

            // --- Dialogs, Status & Overlays ---
            "ContentDialog" => new ContentDialog
            {
                Title = node.Attrs.GetValueOrDefault("title") ?? "",
                PrimaryButtonText = node.Attrs.GetValueOrDefault("primaryButtonText") ?? "",
                SecondaryButtonText = node.Attrs.GetValueOrDefault("secondaryButtonText") ?? "",
                CloseButtonText = node.Attrs.GetValueOrDefault("closeButtonText") ?? "",
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "TeachingTip" => new TeachingTip
            {
                Title = node.Attrs.GetValueOrDefault("title") ?? "",
                Subtitle = node.Attrs.GetValueOrDefault("subtitle") ?? "",
                IsOpen = ParseBool(node.Attrs.GetValueOrDefault("open")) ?? false,
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "InfoBar" => new InfoBar
            {
                Title = node.Attrs.GetValueOrDefault("title") ?? "",
                Message = node.Attrs.GetValueOrDefault("message") ?? "",
                IsOpen = ParseBool(node.Attrs.GetValueOrDefault("open")) ?? true,
                IsClosable = ParseBool(node.Attrs.GetValueOrDefault("closable")) ?? true
            },
            "ProgressBar" => new ProgressBar
            {
                Minimum = ParseDouble(node.Attrs.GetValueOrDefault("minimum")) ?? 0.0,
                Maximum = ParseDouble(node.Attrs.GetValueOrDefault("maximum")) ?? 100.0,
                Value = ParseDouble(node.Attrs.GetValueOrDefault("value")) ?? 0.0,
                IsIndeterminate = ParseBool(node.Attrs.GetValueOrDefault("isIndeterminate")) ?? false,
                ShowPaused = ParseBool(node.Attrs.GetValueOrDefault("showPaused")) ?? false,
                ShowError = ParseBool(node.Attrs.GetValueOrDefault("showError")) ?? false
            },
            "ProgressRing" => new ProgressRing
            {
                IsActive = ParseBool(node.Attrs.GetValueOrDefault("isActive")) ?? true,
                IsIndeterminate = ParseBool(node.Attrs.GetValueOrDefault("isIndeterminate")) ?? true,
                Minimum = ParseDouble(node.Attrs.GetValueOrDefault("minimum")) ?? 0.0,
                Maximum = ParseDouble(node.Attrs.GetValueOrDefault("maximum")) ?? 100.0,
                Value = ParseDouble(node.Attrs.GetValueOrDefault("value")) ?? 0.0
            },
            "ToolTip" => new ToolTip
            {
                Content = AttrOrText(node, "content")
            },
            "Flyout" => CreatePanel(snapshot, node, style, Orientation.Vertical),

            // --- Rich Media, Interop & Specialized Controls ---
            "WebView2" => new WebView2(),
            "MediaPlayerElement" => new MediaPlayerElement
            {
                AutoPlay = ParseBool(node.Attrs.GetValueOrDefault("autoPlay")) ?? false,
                AreTransportControlsEnabled = ParseBool(node.Attrs.GetValueOrDefault("areTransportControlsEnabled")) ?? true
            },
            "SwapChainPanel" => new SwapChainPanel(),
            "ParallaxView" => new ParallaxView
            {
                Child = BuildSingleOrPanel(snapshot, node, style)
            },
            "RefreshContainer" => new RefreshContainer
            {
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "SwipeControl" => new SwipeControl
            {
                Content = BuildSingleOrPanel(snapshot, node, style)
            },
            "SwipeItem" => CreateButton(nodeId, node),
            "SemanticZoom" => new SemanticZoom(),
            "AnnotatedScrollBar" => new AnnotatedScrollBar(),
            "MapControl" => new MapControl(),

            // --- Standard Portable Fallback Tags ---
            "Heading" or "h1" or "h2" or "h3" => CreateTextBlock(node.InlineText(), style, isCode: false),
            "Text" or "p" or "Span" or "span" or "Code" or "code" => CreateTextBlock(node.InlineText(), style, isCode: tag is "Code" or "code"),
            "Spacer" => new Border(),
            "Row" => CreatePanel(snapshot, node, style, Orientation.Horizontal),
            "Item" or "li" => CreateItem(snapshot, node, style),
            _ => CreatePanel(snapshot, node, style, Orientation.Vertical)
        };

        ApplyCommonStyles(el, style, node.Attrs);
        return el;
    }

    private FrameworkElement? BuildSingleOrPanel(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        if (node.Children.Count == 0) return null;
        if (node.Children.Count == 1) return BuildElement(snapshot, node.Children[0]);
        return CreatePanel(snapshot, node, style, Orientation.Vertical);
    }

    private Grid CreateGrid(TreeSnapshot snapshot, YuaiNode node)
    {
        var grid = new Grid();
        foreach (var child in node.Children)
        {
            grid.Children.Add(BuildElement(snapshot, child));
        }
        return grid;
    }

    private RelativePanel CreateRelativePanel(TreeSnapshot snapshot, YuaiNode node)
    {
        var panel = new RelativePanel();
        foreach (var child in node.Children)
        {
            panel.Children.Add(BuildElement(snapshot, child));
        }
        return panel;
    }

    private Canvas CreateCanvas(TreeSnapshot snapshot, YuaiNode node)
    {
        var canvas = new Canvas();
        foreach (var child in node.Children)
        {
            canvas.Children.Add(BuildElement(snapshot, child));
        }
        return canvas;
    }

    private VariableSizedWrapGrid CreateVariableSizedWrapGrid(TreeSnapshot snapshot, YuaiNode node)
    {
        var grid = new VariableSizedWrapGrid();
        foreach (var child in node.Children)
        {
            grid.Children.Add(BuildElement(snapshot, child));
        }
        return grid;
    }

    private SplitView CreateSplitView(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        var sv = new SplitView
        {
            IsPaneOpen = ParseBool(node.Attrs.GetValueOrDefault("isPaneOpen")) ?? false
        };
        if (node.Children.Count > 0) sv.Pane = BuildElement(snapshot, node.Children[0]);
        if (node.Children.Count > 1) sv.Content = BuildElement(snapshot, node.Children[1]);
        return sv;
    }

    private TwoPaneView CreateTwoPaneView(TreeSnapshot snapshot, YuaiNode node)
    {
        var tp = new TwoPaneView();
        if (node.Children.Count > 0) tp.Pane1 = BuildElement(snapshot, node.Children[0]);
        if (node.Children.Count > 1) tp.Pane2 = BuildElement(snapshot, node.Children[1]);
        return tp;
    }

    private NavigationView CreateNavigationView(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        var nav = new NavigationView
        {
            IsPaneOpen = ParseBool(node.Attrs.GetValueOrDefault("isPaneOpen")) ?? true
        };
        var contentChildren = new List<FrameworkElement>();
        foreach (var child in node.Children)
        {
            var built = BuildElement(snapshot, child);
            if (built is NavigationViewItemBase)
            {
                nav.MenuItems.Add(built);
            }
            else
            {
                contentChildren.Add(built);
            }
        }
        if (contentChildren.Count == 1)
        {
            nav.Content = contentChildren[0];
        }
        else if (contentChildren.Count > 1)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 0 };
            foreach (var c in contentChildren) stack.Children.Add(c);
            nav.Content = stack;
        }
        return nav;
    }

    private NavigationViewItem CreateNavigationViewItem(uint nodeId, YuaiNode node)
    {
        var item = new NavigationViewItem { Content = AttrOrText(node, "content") };
        item.Tapped += (_, _) => _host.SendUserEvent(nodeId, "click");
        return item;
    }

    private TabView CreateTabView(TreeSnapshot snapshot, YuaiNode node)
    {
        var tv = new TabView();
        foreach (var child in node.Children)
        {
            tv.TabItems.Add(BuildElement(snapshot, child));
        }
        return tv;
    }

    private Pivot CreatePivot(TreeSnapshot snapshot, YuaiNode node)
    {
        var pivot = new Pivot();
        foreach (var child in node.Children)
        {
            pivot.Items.Add(BuildElement(snapshot, child));
        }
        return pivot;
    }

    private StackPanel CreateTitleBar(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        var panel = CreatePanel(snapshot, node, style, Orientation.Horizontal);
        if (node.Attrs.TryGetValue("title", out var title) && !string.IsNullOrEmpty(title))
        {
            panel.Children.Insert(0, new TextBlock { Text = title });
        }
        return panel;
    }

    private SelectorBar CreateSelectorBar(TreeSnapshot snapshot, YuaiNode node)
    {
        var bar = new SelectorBar();
        foreach (var child in node.Children)
        {
            if (BuildElement(snapshot, child) is SelectorBarItem item)
            {
                bar.Items.Add(item);
            }
        }
        return bar;
    }

    private CommandBar CreateCommandBar(TreeSnapshot snapshot, YuaiNode node)
    {
        var bar = new CommandBar();
        foreach (var child in node.Children)
        {
            if (BuildElement(snapshot, child) is ICommandBarElement cmd)
            {
                bar.PrimaryCommands.Add(cmd);
            }
        }
        return bar;
    }

    private AppBarButton CreateAppBarButton(uint nodeId, YuaiNode node)
    {
        var btn = new AppBarButton { Label = AttrOrText(node, "label") };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private AppBarToggleButton CreateAppBarToggleButton(uint nodeId, YuaiNode node)
    {
        var btn = new AppBarToggleButton
        {
            Label = AttrOrText(node, "label"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        btn.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as AppBarToggleButton)?.IsChecked == true);
        return btn;
    }

    private MenuBar CreateMenuBar(TreeSnapshot snapshot, YuaiNode node)
    {
        var mb = new MenuBar();
        foreach (var child in node.Children)
        {
            if (BuildElement(snapshot, child) is MenuBarItem item)
            {
                mb.Items.Add(item);
            }
        }
        return mb;
    }

    private MenuFlyoutItem CreateMenuFlyoutItem(uint nodeId, YuaiNode node)
    {
        var item = new MenuFlyoutItem { Text = AttrOrText(node, "text") };
        item.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return item;
    }

    private ToggleMenuFlyoutItem CreateToggleMenuFlyoutItem(uint nodeId, YuaiNode node)
    {
        var item = new ToggleMenuFlyoutItem
        {
            Text = AttrOrText(node, "text"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        item.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as ToggleMenuFlyoutItem)?.IsChecked == true);
        return item;
    }

    private RadioMenuFlyoutItem CreateRadioMenuFlyoutItem(uint nodeId, YuaiNode node)
    {
        var item = new RadioMenuFlyoutItem
        {
            Text = AttrOrText(node, "text"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        item.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as RadioMenuFlyoutItem)?.IsChecked == true);
        return item;
    }

    private static RichTextBlock CreateRichTextBlock(YuaiNode node)
    {
        var rtb = new RichTextBlock();
        var para = new Paragraph();
        para.Inlines.Add(new Run { Text = AttrOrText(node, "text") });
        rtb.Blocks.Add(para);
        return rtb;
    }

    private static Image CreateImage(YuaiNode node)
    {
        var img = new Image();
        var src = node.Attrs.GetValueOrDefault("source") ?? node.Attrs.GetValueOrDefault("src");
        if (!string.IsNullOrWhiteSpace(src) && Uri.TryCreate(src, UriKind.Absolute, out var uri))
        {
            img.Source = new BitmapImage(uri);
        }
        return img;
    }

    private static SymbolIcon CreateSymbolIcon(YuaiNode node)
    {
        var icon = new SymbolIcon();
        if (Enum.TryParse<Symbol>(node.Attrs.GetValueOrDefault("symbol"), true, out var sym))
        {
            icon.Symbol = sym;
        }
        return icon;
    }

    private HyperlinkButton CreateHyperlinkButton(uint nodeId, YuaiNode node)
    {
        var btn = new HyperlinkButton { Content = AttrOrText(node, "content") };
        if (node.Attrs.TryGetValue("navigateUri", out var rawUri) && Uri.TryCreate(rawUri, UriKind.Absolute, out var uri))
        {
            btn.NavigateUri = uri;
        }
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private RepeatButton CreateRepeatButton(uint nodeId, YuaiNode node)
    {
        var btn = new RepeatButton { Content = AttrOrText(node, "content") };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private ToggleButton CreateToggleButton(uint nodeId, YuaiNode node)
    {
        var btn = new ToggleButton
        {
            Content = AttrOrText(node, "content"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        btn.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as ToggleButton)?.IsChecked == true);
        return btn;
    }

    private DropDownButton CreateDropDownButton(uint nodeId, YuaiNode node)
    {
        var btn = new DropDownButton { Content = AttrOrText(node, "content") };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private SplitButton CreateSplitButton(uint nodeId, YuaiNode node)
    {
        var btn = new SplitButton { Content = AttrOrText(node, "content") };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private ToggleSplitButton CreateToggleSplitButton(uint nodeId, YuaiNode node)
    {
        var btn = new ToggleSplitButton
        {
            Content = AttrOrText(node, "content"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        btn.IsCheckedChanged += (s, _) => _host.SendUserEvent(nodeId, "change", s.IsChecked);
        return btn;
    }

    private RadioButton CreateRadioButton(uint nodeId, YuaiNode node)
    {
        var rb = new RadioButton
        {
            Content = AttrOrText(node, "content"),
            IsChecked = ParseBool(node.Attrs.GetValueOrDefault("isChecked")) ?? false
        };
        rb.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as RadioButton)?.IsChecked == true);
        return rb;
    }

    private RadioButtons CreateRadioButtons(TreeSnapshot snapshot, YuaiNode node)
    {
        var rbs = new RadioButtons
        {
            Header = node.Attrs.GetValueOrDefault("header") ?? ""
        };
        foreach (var child in node.Children)
        {
            rbs.Items.Add(BuildElement(snapshot, child));
        }
        return rbs;
    }

    private Slider CreateSlider(uint nodeId, YuaiNode node)
    {
        var slider = new Slider
        {
            Minimum = ParseDouble(node.Attrs.GetValueOrDefault("minimum")) ?? 0.0,
            Maximum = ParseDouble(node.Attrs.GetValueOrDefault("maximum")) ?? 100.0,
            Value = ParseDouble(node.Attrs.GetValueOrDefault("value")) ?? 0.0
        };
        slider.ValueChanged += (_, e) => _host.SendUserEvent(nodeId, "change", e.NewValue);
        return slider;
    }

    private RatingControl CreateRatingControl(uint nodeId, YuaiNode node)
    {
        var rc = new RatingControl
        {
            MaxRating = ParseInt(node.Attrs.GetValueOrDefault("maxRating")) ?? 5,
            Value = ParseDouble(node.Attrs.GetValueOrDefault("value")) ?? -1.0
        };
        rc.ValueChanged += (s, _) => _host.SendUserEvent(nodeId, "change", s.Value);
        return rc;
    }

    private PasswordBox CreatePasswordBox(uint nodeId, YuaiNode node)
    {
        var pb = new PasswordBox
        {
            Password = node.Attrs.GetValueOrDefault("password") ?? "",
            PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? ""
        };
        pb.PasswordChanged += (s, _) =>
        {
            if (s is PasswordBox box && box.Password != (node.Attrs.GetValueOrDefault("password") ?? ""))
            {
                _host.SendUserEvent(nodeId, "input", box.Password);
            }
        };
        return pb;
    }

    private AutoSuggestBox CreateAutoSuggestBox(uint nodeId, YuaiNode node)
    {
        var asb = new AutoSuggestBox
        {
            Text = node.Attrs.GetValueOrDefault("text") ?? "",
            PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? ""
        };
        asb.TextChanged += (s, _) => _host.SendUserEvent(nodeId, "input", s.Text);
        return asb;
    }

    private NumberBox CreateNumberBox(uint nodeId, YuaiNode node)
    {
        var nb = new NumberBox
        {
            Minimum = ParseDouble(node.Attrs.GetValueOrDefault("minimum")) ?? double.MinValue,
            Maximum = ParseDouble(node.Attrs.GetValueOrDefault("maximum")) ?? double.MaxValue,
            Value = ParseDouble(node.Attrs.GetValueOrDefault("value")) ?? 0.0
        };
        nb.ValueChanged += (_, e) => _host.SendUserEvent(nodeId, "change", e.NewValue);
        return nb;
    }

    private ComboBox CreateComboBox(uint nodeId, YuaiNode node)
    {
        var cb = new ComboBox
        {
            PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? ""
        };
        foreach (var item in ParseStringList(node.Attrs.GetValueOrDefault("items")))
        {
            cb.Items.Add(item);
        }
        if (ParseInt(node.Attrs.GetValueOrDefault("selectedIndex")) is int idx && idx >= 0 && idx < cb.Items.Count)
        {
            cb.SelectedIndex = idx;
        }
        cb.SelectionChanged += (s, _) =>
        {
            if (s is ComboBox box)
            {
                _host.SendUserEvent(nodeId, "change", box.SelectedIndex);
            }
        };
        return cb;
    }

    private T CreateItemsControl<T>(T control, TreeSnapshot snapshot, YuaiNode node) where T : ItemsControl
    {
        foreach (var child in node.Children)
        {
            control.Items.Add(BuildElement(snapshot, child));
        }
        return control;
    }

    private TreeView CreateTreeView(TreeSnapshot snapshot, YuaiNode node)
    {
        var tv = new TreeView();
        foreach (var child in node.Children)
        {
            tv.RootNodes.Add(new TreeViewNode { Content = BuildElement(snapshot, child) });
        }
        return tv;
    }

    private static TextBlock CreateTextBlock(
        string text,
        Dictionary<string, string> style,
        bool isCode
    )
    {
        var tb = new TextBlock { Text = text };
        if (ParsePx(style.GetValueOrDefault("font-size")) is double fs)
        {
            tb.FontSize = fs;
        }
        if (style.GetValueOrDefault("white-space") is string ws)
        {
            tb.TextWrapping = ws == "nowrap" ? TextWrapping.NoWrap : TextWrapping.Wrap;
        }
        var fw = style.GetValueOrDefault("font-weight")?.ToLowerInvariant();
        if (fw != null)
        {
            tb.FontWeight = fw switch
            {
                "bold" or "700" => FontWeights.Bold,
                "600" or "semibold" => FontWeights.SemiBold,
                "500" or "medium" => FontWeights.Medium,
                "300" or "light" => FontWeights.Light,
                "normal" or "400" => FontWeights.Normal,
                _ => tb.FontWeight,
            };
        }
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
        if (style.GetValueOrDefault("text-align")?.ToLowerInvariant() is string ta)
        {
            tb.TextAlignment = ta switch
            {
                "center" => TextAlignment.Center,
                "right" or "end" => TextAlignment.Right,
                "justify" => TextAlignment.Justify,
                "left" or "start" => TextAlignment.Left,
                _ => tb.TextAlignment,
            };
        }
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
            Content = AttrOrText(node, "content"),
            IsEnabled = !node.Attrs.TryGetValue("disabled", out var d) || d == "false"
        };
        btn.Click += (_, _) => _host.SendUserEvent(nodeId, "click");
        return btn;
    }

    private TextBox CreateTextBox(uint nodeId, YuaiNode node)
    {
        var initial = node.Attrs.GetValueOrDefault("text") ?? node.Attrs.GetValueOrDefault("value") ?? "";
        var tb = new TextBox
        {
            Text = initial,
            PlaceholderText = node.Attrs.GetValueOrDefault("placeholderText") ?? node.Attrs.GetValueOrDefault("placeholder") ?? ""
        };
        tb.TextChanged += (s, _) =>
        {
            if (s is TextBox box && box.Text != initial)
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
            Content = AttrOrText(node, "content"),
            IsChecked = (ParseBool(node.Attrs.GetValueOrDefault("isChecked"))
                ?? ParseBool(node.Attrs.GetValueOrDefault("checked"))) == true
        };
        cb.Click += (s, _) => _host.SendUserEvent(nodeId, "change", (s as CheckBox)?.IsChecked == true);
        return cb;
    }

    private ToggleSwitch CreateToggleSwitch(uint nodeId, YuaiNode node)
    {
        var sw = new ToggleSwitch
        {
            Header = node.Attrs.GetValueOrDefault("header") ?? "",
            IsOn = (ParseBool(node.Attrs.GetValueOrDefault("isOn"))
                ?? ParseBool(node.Attrs.GetValueOrDefault("checked"))) == true
        };
        sw.Toggled += (s, _) => _host.SendUserEvent(nodeId, "change", (s as ToggleSwitch)?.IsOn == true);
        return sw;
    }

    private FrameworkElement CreateItem(TreeSnapshot snapshot, YuaiNode node, Dictionary<string, string> style)
    {
        var panel = CreatePanel(snapshot, node, style, Orientation.Horizontal);
        if (node.HasEvent("click"))
        {
            var id = node.Id;
            panel.Tapped += (_, _) => _host.SendUserEvent(id, "click");
        }
        return panel;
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
            Spacing = ParsePx(style.GetValueOrDefault("gap"))
                ?? ParseDouble(node.Attrs.GetValueOrDefault("spacing"))
                ?? 0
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

    private static string AttrOrText(YuaiNode node, string attr)
    {
        if (node.Attrs.TryGetValue(attr, out var v) && !string.IsNullOrEmpty(v)) return v;
        return node.InlineText();
    }

    private static Orientation ParseOrientation(string? raw, Orientation fallback) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "horizontal" => Orientation.Horizontal,
            "vertical" => Orientation.Vertical,
            _ => fallback
        };

    private static bool? ParseBool(string? raw) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => null
        };

    private static int? ParseInt(string? raw) =>
        int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? ParseDouble(string? raw) =>
        double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static List<string> ParseStringList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']')) trimmed = trimmed[1..^1];
        return trimmed
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().Trim('"', '\''))
            .Where(s => s.Length > 0)
            .ToList();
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
                byte.TryParse(hex[0..2], NumberStyles.HexNumber, null, out var r) &&
                byte.TryParse(hex[2..4], NumberStyles.HexNumber, null, out var g) &&
                byte.TryParse(hex[4..6], NumberStyles.HexNumber, null, out var b))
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
