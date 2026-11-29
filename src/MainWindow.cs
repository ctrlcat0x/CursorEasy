using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;
using Windows.UI.ViewManagement;

namespace CursorEasy;

internal sealed class MainWindow : Window
{
    private sealed record Card(CursorPack Pack, Button Button, Border Stage, Image Image,
        TextBlock Badge, TextBlock Detail);

    private readonly UISettings _settings = new();
    private readonly NativePreview _renderer = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Stopwatch _previewClock = new();
    private readonly byte[] _previewPixels = new byte[NativePreview.Size * NativePreview.Size * 4];
    private readonly IDictionary<string, WriteableBitmap> _thumbnails = new Dictionary<string, WriteableBitmap>();
    private readonly List<Card> _cards = [];
    private readonly HashSet<string> _hiddenCategories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Grid _favouritesGrid = new();
    private readonly Grid _browseGrid = new();
    private readonly StackPanel _favouritesSection = new() { Spacing = 12 };
    private readonly StackPanel _browseSection = new() { Spacing = 12 };
    private readonly TextBlock _favouritesCount = Text("", 12, secondary: true);
    private readonly TextBlock _browseCount = Text("", 12, secondary: true);
    private readonly TextBlock _heading = Text("Browse", 28, semibold: true);
    private readonly AutoSuggestBox _search = new()
    {
        PlaceholderText = "Search cursor packs", QueryIcon = new SymbolIcon(Symbol.Find),
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly DropDownButton _filter = new()
    {
        Content = "Filter", VerticalAlignment = VerticalAlignment.Stretch, IsEnabled = false
    };
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false
    };
    private readonly Button _restore = Action("Restore previous", "\uE72B");
    private readonly TextBlock _empty = Text("No cursor packs match your search.", 14, secondary: true);
    private readonly TextBlock _selectionTitle = Text("", 14, semibold: true);
    private readonly TextBlock _selectionDetail = Text("", 12, secondary: true);
    private readonly TextBlock _noticeText = Text("", 13);
    private readonly Button _favouriteButton = Action("Favourite", "\uE734");
    private readonly Button _applyButton = Action("Apply cursors", "\uE835");
    private readonly Border _actions = new()
    {
        Style = AppStyle("CursorFloatingSurfaceStyle"),
        Padding = new Thickness(14, 10, 10, 10),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(14, 0, 14, 20), Visibility = Visibility.Collapsed
    };
    private readonly Border _notice = new()
    {
        Style = AppStyle("CursorFloatingSurfaceStyle"),
        Padding = new Thickness(12, 8, 12, 8),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(14, 0, 14, 96), Visibility = Visibility.Collapsed,
        MaxWidth = 540, IsHitTestVisible = false
    };

    private HashSet<string> _favourites = new(StringComparer.OrdinalIgnoreCase);
    private CursorPack? _selection;
    private string? _applied;
    private Card? _previewCard;
    private WriteableBitmap? _livePreview;
    private int[] _durations = [];
    private int _previewRole = -1;
    private int _previewFrame = -1;
    private int _columns = 1;

    public MainWindow()
    {
        Title = "CursorEasy";
        SystemBackdrop = new MicaBackdrop();
        var root = new Grid
        {
            Style = AppStyle("CursorWindowSurfaceStyle"),
            KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden
        };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        Content = root;

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "CursorEasy.ico"));
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            var titleBar = new TitleBar
            {
                Title = Title,
                IconSource = new ImageIconSource
                {
                    ImageSource = new BitmapImage(new Uri("ms-appx:///Assets/CursorEasy.png"))
                }
            };
            root.Children.Add(titleBar);
            SetTitleBar(titleBar);
        }
        ConfigureWindow();

        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        Add(root, content, 1);

        var searchRow = new Grid
        {
            Margin = new Thickness(24, 16, 24, 4), ColumnSpacing = 8, MinHeight = 32,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { _search, _filter }
        };
        Grid.SetColumn(_filter, 1);
        _search.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("ms-appx:///SearchResources.xaml")
        });
        AutomationProperties.SetName(_search, "Search cursor packs");
        AutomationProperties.SetName(_filter, "Filter by category");
        Add(content, searchRow, 0);

        _favouritesSection.Children.Add(SectionHeader(Text("Favourites", 28, semibold: true), _favouritesCount));
        _favouritesSection.Children.Add(_favouritesGrid);
        _browseSection.Children.Add(SectionHeader(_heading, _browseCount, _restore));
        _browseSection.Children.Add(_browseGrid);
        var gallery = new StackPanel
        {
            Spacing = 24, Padding = new Thickness(24, 12, 24, 106),
            Children = { _favouritesSection, _browseSection, _empty }
        };
        _scroll.Content = gallery;
        Add(content, _scroll, 1);
        _scroll.SizeChanged += (_, args) =>
        {
            int columns = Math.Clamp((int)((args.NewSize.Width - 48 + 10) / 152), 1, 8);
            if (_columns != columns)
            {
                _columns = columns;
                RefreshGallery();
            }
        };

        _applyButton.Style = AppStyle("AccentButtonStyle");
        var selectionLabel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Width = 150, Spacing = 2,
            Children = { _selectionTitle, _selectionDetail }
        };
        _selectionTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { selectionLabel, _favouriteButton, _applyButton }
        };
        _actions.Child = actions;
        _noticeText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_noticeText, AutomationLiveSetting.Polite);
        _notice.Child = _noticeText;
        Add(content, _actions, 1);
        Add(content, _notice, 1);
        root.SizeChanged += (_, args) => selectionLabel.Visibility = args.NewSize.Width >= 505 ? Visibility.Visible : Visibility.Collapsed;

        _search.TextChanged += (_, _) => UpdateGalleryQuery();
        _restore.Click += (_, _) => Run(() =>
        {
            WindowsScheme.Restore();
            RefreshScheme();
            Notify("Previous cursor scheme restored.");
        });
        _favouriteButton.Click += (_, _) => Run(() =>
        {
            if (_selection is null)
                return;
            _favourites = Preferences.ToggleFavourite(_selection.Id);
            RefreshGallery();
            UpdateSelection();
            Notify(_favourites.Contains(_selection.Id) ? "Added to favourites." : "Removed from favourites.");
        });
        _applyButton.Click += (_, _) => Run(() =>
        {
            if (_selection is null)
                return;
            WindowsScheme.Apply(_selection);
            RefreshScheme();
            Notify($"{_selection.Name} applied.");
        });

        _timer.Tick += (_, _) =>
        {
            try { RenderPreview(); }
            catch (Exception error)
            {
                StopPreview();
                Notify(error.Message);
            }
        };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _notice.Visibility = Visibility.Collapsed;
        };
        root.KeyboardAccelerators.Add(Shortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => _search.Focus(FocusState.Keyboard)));
        root.KeyboardAccelerators.Add(Shortcut(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (_selection is not null)
            {
                var card = _cards.Single(card => card.Pack == _selection);
                Select(null);
                card.Button.Focus(FocusState.Keyboard);
            }
            else if (_search.Text.Length > 0)
                _search.Text = "";
        }));
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
                StopPreview();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _noticeTimer.Stop();
            _renderer.Dispose();
        };
        Run(() => _favourites = Preferences.Favourites());
        try
        {
            var packs = Catalog.Read();
            foreach (var pack in packs)
                _cards.Add(CreateCard(pack));
            SetUpCategoryFilter(packs);
        }
        catch (Exception error)
        {
            _empty.Text = $"Couldn't load the cursor collection. {error.Message}";
            _search.IsEnabled = false;
        }
        Run(RefreshScheme);
        RefreshGallery();
    }

    private void ConfigureWindow()
    {
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(handle) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)(1080 * scale), area.Width);
        int height = Math.Min((int)(760 * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(380 * scale), area.Width);
            presenter.PreferredMinimumHeight = Math.Min((int)(350 * scale), area.Height);
        }
    }

    private Card CreateCard(CursorPack pack)
    {
        var image = new Image
        {
            Width = NativePreview.Size, Height = NativePreview.Size, Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var badge = Text("", 12, semibold: true);
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(0, 5, 7, 0);
        var stage = new Border
        {
            Height = 90,
            Child = new Grid { Children = { image, badge } }
        };
        var name = Text(pack.Name, 13, semibold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = Text("", 12, secondary: true);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Style = AppStyle("CursorCardStyle"),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 9),
            Content = new StackPanel { Spacing = 7, Children = { stage, new StackPanel { Spacing = 2, Children = { name, detail } } } }
        };
        AutomationProperties.SetName(button, $"{pack.Name}, {pack.Assets.Length} cursors");
        AutomationProperties.SetHelpText(button, "Select to see favourite and apply actions.");
        var card = new Card(pack, button, stage, image, badge, detail);
        ResetPreview(card);
        button.Click += (_, _) => Select(pack);
        button.PointerEntered += (_, _) => StartPreview(card);
        button.PointerExited += (_, _) =>
        {
            if (_previewCard == card)
                StopPreview();
        };
        button.GotFocus += (_, _) =>
        {
            if (button.FocusState == FocusState.Keyboard)
                StartPreview(card);
        };
        button.LostFocus += (_, _) =>
        {
            if (_previewCard == card)
                StopPreview();
        };
        return card;
    }

    private void RefreshGallery()
    {
        StopPreview();
        var visible = _cards.Where(card => Matches(card.Pack)).ToArray();
        var favourites = visible.Where(card => _favourites.Contains(card.Pack.Id)).ToArray();
        var browse = visible.Where(card => !_favourites.Contains(card.Pack.Id)).ToArray();
        _favouritesGrid.Children.Clear();
        _browseGrid.Children.Clear();
        Fill(_favouritesGrid, favourites);
        Fill(_browseGrid, browse);
        _favouritesSection.Visibility = favourites.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _browseSection.Visibility = browse.Length > 0 || _restore.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _browseCount.Text = CountLabel(browse.Length, "pack");
        _favouritesCount.Text = CountLabel(favourites.Length, "pack");
        UpdateSelection();
    }

    private void Fill(Grid grid, Card[] cards)
    {
        grid.ColumnSpacing = 10;
        grid.RowSpacing = 10;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int i = 0; i < _columns; i++)
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < cards.Length; i++)
        {
            if (i % _columns == 0)
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(cards[i].Button, i % _columns);
            Grid.SetRow(cards[i].Button, i / _columns);
            grid.Children.Add(cards[i].Button);
        }
    }

    private void SetUpCategoryFilter(CursorPack[] packs)
    {
        var choices = new StackPanel();
        foreach (string category in packs.Select(pack => pack.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var checkbox = new CheckBox { Content = category, IsChecked = true };
            checkbox.Checked += (_, _) =>
            {
                _hiddenCategories.Remove(category);
                UpdateGalleryQuery();
            };
            checkbox.Unchecked += (_, _) =>
            {
                _hiddenCategories.Add(category);
                UpdateGalleryQuery();
            };
            choices.Children.Add(checkbox);
        }

        _filter.Flyout = new Flyout { Content = choices, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        _filter.IsEnabled = choices.Children.Count > 0;
    }

    private void UpdateGalleryQuery()
    {
        _empty.Text = _hiddenCategories.Count == 0
            ? "No cursor packs match your search."
            : "No cursor packs match. Check more categories or change your search.";
        if (_selection is not null && !Matches(_selection))
            Select(null);
        RefreshGallery();
        _scroll.ChangeView(null, 0, null, !_settings.AnimationsEnabled);
    }

    private bool Matches(CursorPack pack) => !_hiddenCategories.Contains(pack.Category) &&
        _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => pack.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                         pack.SourceName.Contains(term, StringComparison.OrdinalIgnoreCase));

    private void RefreshScheme()
    {
        _applied = WindowsScheme.CurrentName();
        _restore.Visibility = WindowsScheme.CanRestore() ? Visibility.Visible : Visibility.Collapsed;
        RefreshGallery();
    }

    private void Select(CursorPack? pack)
    {
        bool reveal = _selection is null && pack is not null;
        if (_selection != pack)
        {
            _noticeTimer.Stop();
            _notice.Visibility = Visibility.Collapsed;
        }
        _selection = pack;
        UpdateSelection();
        if (reveal)
            AnimateIn(_actions);
    }

    private void UpdateSelection()
    {
        foreach (var card in _cards)
        {
            bool selected = _selection == card.Pack;
            card.Button.Style = AppStyle(selected ? "CursorSelectedCardStyle" : "CursorCardStyle");
            bool applied = _applied == card.Pack.Name;
            card.Badge.Text = applied ? "\uE73E" : _favourites.Contains(card.Pack.Id) ? "\uE735" : "";
            card.Badge.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            string status = applied ? ", applied" : _favourites.Contains(card.Pack.Id) ? ", favourite" : "";
            AutomationProperties.SetName(card.Button, $"{card.Pack.Name}, {CountLabel(card.Pack.Assets.Length, "cursor")}{status}");
        }

        _actions.Visibility = _selection is null ? Visibility.Collapsed : Visibility.Visible;
        if (_selection is null)
            return;

        bool favourite = _favourites.Contains(_selection.Id);
        _selectionTitle.Text = _selection.Name;
        bool isApplied = _applied == _selection.Name;
        _selectionDetail.Text = isApplied ? "Currently applied" : CountLabel(_selection.Assets.Length, "cursor");
        SetAction(_favouriteButton, favourite ? "Remove favourite" : "Favourite", favourite ? "\uE735" : "\uE734");
        SetAction(_applyButton, isApplied ? "Applied" : "Apply cursors", isApplied ? "\uE73E" : "\uE835");
        _applyButton.IsEnabled = !isApplied;
    }

    private void StartPreview(Card card)
    {
        if (_previewCard == card)
            return;
        StopPreview();
        _previewCard = card;
        card.Detail.Text = Catalog.PreviewLabel(card.Pack, card.Pack.Assets[0]);
        if (!_settings.AnimationsEnabled)
            return;

        ScaleStage(card.Stage, 1.025f);
        _livePreview = new WriteableBitmap(NativePreview.Size, NativePreview.Size);
        _previewClock.Restart();
        _timer.Start();
    }

    private void StopPreview()
    {
        _timer.Stop();
        _previewClock.Stop();
        if (_previewCard is not null)
        {
            ScaleStage(_previewCard.Stage, 1);
            ResetPreview(_previewCard);
        }
        _previewCard = null;
        _livePreview = null;
        _previewRole = -1;
        _previewFrame = -1;
    }

    private void RenderPreview()
    {
        if (_previewCard is not { } card || _livePreview is null)
            return;
        long elapsed = _previewClock.ElapsedMilliseconds;
        const int perRole = 1000;
        int role = (int)(elapsed / perRole % card.Pack.Assets.Length);
        if (role != _previewRole)
        {
            var asset = card.Pack.Assets[role];
            _renderer.Load(asset.PathOnDisk);
            _durations = NativePreview.ReadFrameDurations(asset);
            _previewRole = role;
            _previewFrame = -1;
        }

        long offset = elapsed % perRole % _durations.Sum();
        int frame = 0;
        while (offset >= _durations[frame])
            offset -= _durations[frame++];
        if (frame == _previewFrame)
            return;

        Draw(_livePreview, frame);
        card.Image.Source = _livePreview;
        if (_previewFrame == -1)
            card.Detail.Text = Catalog.PreviewLabel(card.Pack, card.Pack.Assets[role]);
        _previewFrame = frame;
    }

    private void ResetPreview(Card card)
    {
        var asset = card.Pack.Assets[0];
        if (!_thumbnails.TryGetValue(asset.Resource, out var thumbnail))
        {
            thumbnail = new WriteableBitmap(NativePreview.Size, NativePreview.Size);
            _renderer.Load(asset.PathOnDisk);
            Draw(thumbnail, 0);
            _thumbnails[asset.Resource] = thumbnail;
        }
        card.Image.Source = thumbnail;
        card.Detail.Text = CountLabel(card.Pack.Assets.Length, "cursor");
    }

    private void Draw(WriteableBitmap bitmap, int frame)
    {
        _renderer.ReadFrame(frame, _previewPixels);
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Position = 0;
        stream.Write(_previewPixels);
        bitmap.Invalidate();
    }

    private void ScaleStage(FrameworkElement element, float scale)
    {
        if (!_settings.AnimationsEnabled)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = TimeSpan.FromMilliseconds(160);
        animation.InsertKeyFrame(1, new Vector3(scale, scale, 1));
        visual.StartAnimation("Scale", animation);
    }

    private void AnimateIn(FrameworkElement element)
    {
        if (!_settings.AnimationsEnabled)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
        opacity.Duration = TimeSpan.FromMilliseconds(180);
        opacity.InsertKeyFrame(0, 0);
        opacity.InsertKeyFrame(1, 1);
        visual.StartAnimation("Opacity", opacity);
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception error) { Notify(error.Message); }
    }

    private void Notify(string message)
    {
        _noticeTimer.Stop();
        _notice.Margin = new Thickness(14, 0, 14, _selection is null ? 20 : 96);
        _noticeText.Text = message;
        _notice.Visibility = Visibility.Visible;
        if (FrameworkElementAutomationPeer.FromElement(_noticeText) is AutomationPeer peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        AnimateIn(_notice);
        _noticeTimer.Start();
    }

    private static Grid SectionHeader(TextBlock heading, TextBlock count, Button? action = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        grid.Children.Add(heading);

        var trailing = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center
        };
        if (action is not null)
            trailing.Children.Add(action);
        trailing.Children.Add(count);
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);
        return grid;
    }

    private static KeyboardAccelerator Shortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action invoke)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            invoke();
            args.Handled = true;
        };
        return accelerator;
    }

    private static Button Action(string label, string icon)
    {
        var button = new Button { MinHeight = 38, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6) };
        SetAction(button, label, icon);
        return button;
    }

    private static void SetAction(Button button, string label, string icon)
    {
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
            Children = { Glyph(icon, 13), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } } };
        AutomationProperties.SetName(button, label);
    }

    private static FontIcon Glyph(string icon, double size) => new()
    {
        Glyph = icon, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")
    };

    private static TextBlock Text(string text, double size, bool semibold = false, bool secondary = false)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = semibold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
        };
        if (secondary)
            block.Style = AppStyle("CursorSecondaryTextStyle");
        return block;
    }

    private static Style AppStyle(string key) => (Style)Application.Current.Resources[key];

    private static string CountLabel(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static void Add(Grid grid, FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
