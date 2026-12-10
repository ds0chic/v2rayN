using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;

namespace v2rayN.Desktop.Common;

// Command implementations for AiAutomation. Everything that touches controls runs on the UI thread.
internal static class AiAutomationCommands
{
    private const int MaxTreeNodes = 2000;
    private const int DefaultTreeDepth = 12;
    private const int UiTimeoutSeconds = 10;
    private const int MaxWaitMs = 10000;

    // Click/set refuse controls whose x:Name contains any of these (case-insensitive).
    private static readonly string[] DeniedNameParts =
    [
        "firewall", "rebootasadmin", "uwp", "sudo", "pass", "startboot", "autorun"
    ];

    // Text of these controls is never echoed; they are masked as "***".
    private static readonly string[] MaskedNameParts = ["pass", "user"];

    public static async Task<(JsonObject Response, bool ExitAfterReply)> ExecuteAsync(string line)
    {
        List<string> tokens;
        try
        {
            tokens = Tokenize(line);
        }
        catch (FormatException ex)
        {
            return (Error(ex.Message), false);
        }

        if (tokens.Count == 0)
        {
            return (Error("empty command"), false);
        }

        var cmd = tokens[0].ToLowerInvariant();
        Logging.SaveLog($"AiAutomation command: {cmd}");

        switch (cmd)
        {
            case "wait":
                return (await WaitAsync(tokens), false);
            case "burst":
                return (await BurstAsync(tokens), false);
            case "exit":
                return (Ok(new JsonObject { ["exiting"] = true }), true);
        }

        try
        {
            var completion = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    completion.TrySetResult(Dispatch(cmd, tokens));
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });

            var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(UiTimeoutSeconds)));
            if (finished != completion.Task)
            {
                return (Error($"UI thread did not respond within {UiTimeoutSeconds} seconds"), false);
            }

            return (await completion.Task, false);
        }
        catch (Exception ex)
        {
            return (Error(ex.Message), false);
        }
    }

    private static JsonObject Dispatch(string cmd, List<string> tokens)
    {
        return cmd switch
        {
            "windows" => ListWindows(),
            "tree" => Tree(tokens),
            "click" => Click(tokens),
            "set" => Set(tokens),
            "text" => Text(tokens),
            "shot" => Shot(tokens),
            "close" => Close(tokens),
            "radii" => Radii(tokens),
            "size" => Size(tokens),
            "dismiss" => Dismiss(tokens),
            "key" => KeyPress(tokens),
            "open" => OpenPopup(tokens),
            "iconmode" => IconMode(tokens),
            "clashui" => ClashUi(tokens),
            "toast" => Toast(tokens),
            "quit" => Quit(),
            _ => Error($"unknown command: {cmd}"),
        };
    }

    private static async Task<JsonObject> WaitAsync(List<string> tokens)
    {
        if (tokens.Count != 2 || !int.TryParse(tokens[1], out var ms) || ms < 0 || ms > MaxWaitMs)
        {
            return Error($"usage: wait <milliseconds 0-{MaxWaitMs}>");
        }

        await Task.Delay(ms);
        return Ok();
    }

    // burst <output dir> <frames 1-120> <interval ms 0-500> [window title text]
    // Renders consecutive frames of a window (open popups composited) to <dir>/f000.png...; nothing is captured from
    // the screen, so the window may be covered or in the background. Each frame records its elapsed milliseconds.
    private static async Task<JsonObject> BurstAsync(List<string> tokens)
    {
        if (tokens.Count < 4
            || !int.TryParse(tokens[2], out var frames) || frames is < 1 or > 120
            || !int.TryParse(tokens[3], out var interval) || interval is < 0 or > 500)
        {
            return Error("usage: burst <output dir> <frames 1-120> <interval ms 0-500> [window title text]");
        }

        var dir = Path.GetFullPath(tokens[1]);
        var title = string.Join(' ', tokens.Skip(4));
        Directory.CreateDirectory(dir);
        var times = new JsonArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < frames; i++)
        {
            var file = Path.Combine(dir, $"f{i:000}.png");
            var error = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var window = FindWindow(title);
                if (window is null || !window.IsVisible)
                {
                    return "window not found or hidden";
                }

                using var bitmap = RenderFrame(window, out var renderError);
                bitmap?.Save(file, new PngBitmapEncoderOptions());
                return bitmap is null ? renderError : null;
            });
            if (error is not null)
            {
                return Error(error);
            }

            times.Add(clock.ElapsedMilliseconds);
            if (interval > 0)
            {
                await Task.Delay(interval);
            }
        }

        return Ok(new JsonObject { ["dir"] = dir, ["frames"] = frames, ["ms"] = times });
    }

    // Renders a window at its render scaling, then draws every open popup (menus, combo drop-downs, tooltips) that
    // lives in its own top-level on top, at its on-screen offset from the window's client area.
    private static RenderTargetBitmap? RenderFrame(Window window, out string error)
    {
        error = string.Empty;
        var scale = window.RenderScaling;
        var widthDip = window.ClientSize.Width;
        var heightDip = window.ClientSize.Height;
        if (!double.IsFinite(widthDip) || !double.IsFinite(heightDip) || widthDip <= 0 || heightDip <= 0 || !double.IsFinite(scale) || scale <= 0)
        {
            error = "window has no measured size yet";
            return null;
        }

        var dpi = new Vector(96, 96);
        var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(widthDip), (int)Math.Round(heightDip)), dpi);
        bitmap.Render(window);

        var origin = window.PointToScreen(new Point(0, 0));
        var flyoutTopLevels = window.GetSelfAndVisualDescendants().OfType<Button>()
            .Select(b => (b.Flyout as Flyout)?.Content as Control)
            .OfType<Control>()
            .Where(c => c.IsEffectivelyVisible)
            .Select(TopLevel.GetTopLevel);
        var hosts = window.GetSelfAndVisualDescendants().OfType<Popup>()
            .Concat(window.GetLogicalDescendants().OfType<Popup>())
            .Distinct()
            .Where(p => p.IsOpen && p.Child is not null)
            .Select(p => TopLevel.GetTopLevel(p.Child))
            .Concat(flyoutTopLevels)
            .OfType<TopLevel>()
            .Where(t => !ReferenceEquals(t, window) && t.IsVisible)
            .Distinct()
            .ToList();
        if (hosts.Count == 0)
        {
            return bitmap;
        }

        using (var ctx = bitmap.CreateDrawingContext(false))
        {
            foreach (var host in hosts)
            {
                var size = host.ClientSize;
                if (size.Width <= 0 || size.Height <= 0)
                {
                    continue;
                }

                using var layer = new RenderTargetBitmap(new PixelSize((int)Math.Round(size.Width), (int)Math.Round(size.Height)), dpi);
                layer.Render(host);
                var at = host.PointToScreen(new Point(0, 0));
                var x = (at.X - origin.X) / scale;
                var y = (at.Y - origin.Y) / scale;
                ctx.DrawImage(layer, new Rect(0, 0, size.Width, size.Height), new Rect(x, y, size.Width, size.Height));
            }
        }

        return bitmap;
    }

    #region Commands

    private static JsonObject ListWindows()
    {
        var lifetime = Lifetime();
        if (lifetime is null)
        {
            return Error("not a classic desktop application");
        }

        var list = new JsonArray();
        foreach (var w in lifetime.Windows)
        {
            list.Add(new JsonObject
            {
                ["title"] = w.Title ?? string.Empty,
                ["type"] = w.GetType().Name,
                ["width"] = w.Bounds.Width,
                ["height"] = w.Bounds.Height,
                ["visible"] = w.IsVisible,
                ["active"] = w.IsActive,
                ["main"] = ReferenceEquals(w, lifetime.MainWindow),
            });
        }

        return Ok(new JsonObject { ["windows"] = list });
    }

    private static JsonObject Tree(List<string> tokens)
    {
        var args = tokens.Skip(1).ToList();
        var depth = DefaultTreeDepth;
        if (args.Count > 0 && int.TryParse(args[^1], out var parsedDepth))
        {
            depth = Math.Clamp(parsedDepth, 1, 50);
            args.RemoveAt(args.Count - 1);
        }

        var window = FindWindow(string.Join(' ', args));
        if (window is null)
        {
            return Error("window not found");
        }

        var budget = new TreeBudget();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var root = BuildNode(window, 0, depth, budget, visited);
        return Ok(new JsonObject
        {
            ["window"] = window.Title ?? string.Empty,
            ["nodeCount"] = budget.Count,
            ["truncated"] = budget.Truncated,
            ["tree"] = root,
        });
    }

    private static JsonObject Click(List<string> tokens)
    {
        if (tokens.Count != 2)
        {
            return Error("usage: click <x:Name>");
        }

        var name = tokens[1];
        if (IsDeniedName(name))
        {
            return Error($"click refused: '{name}' is blocked by the automation safety list");
        }

        var control = FindControl(name);
        if (control is null)
        {
            return Error($"control not found: {name}");
        }

        if (!control.IsEffectivelyEnabled)
        {
            return Error($"control is disabled: {name}");
        }

        switch (control)
        {
            case ToggleButton toggle:
                toggle.IsChecked = toggle.IsChecked != true;
                break;
            case Button button:
                ClickCommandSource(button, Button.ClickEvent, button);
                break;
            case MenuItem menuItem:
                ClickCommandSource(menuItem, MenuItem.ClickEvent, menuItem);
                break;
            case TabItem tabItem:
                tabItem.IsSelected = true;
                break;
            case ComboBoxItem comboItem:
                comboItem.IsSelected = true;
                break;
            case Ursa.Controls.SelectionListItem selectionItem:
                selectionItem.IsSelected = true;
                break;
            case TabStripItem tabStripItem:
                tabStripItem.IsSelected = true;
                break;
            case ListBoxItem listBoxItem:
                listBoxItem.IsSelected = true;
                break;
            default:
                return Error($"click not supported for {control.GetType().Name}: {name}");
        }

        return Ok(new JsonObject { ["name"] = name, ["type"] = control.GetType().Name });
    }

    private static JsonObject Set(List<string> tokens)
    {
        if (tokens.Count < 3)
        {
            return Error("usage: set <x:Name> <value>");
        }

        var name = tokens[1];
        if (IsDeniedName(name))
        {
            return Error($"set refused: '{name}' is blocked by the automation safety list");
        }

        var value = string.Join(' ', tokens.Skip(2));
        var control = FindControl(name);
        if (control is null)
        {
            return Error($"control not found: {name}");
        }

        if (!control.IsEffectivelyEnabled)
        {
            return Error($"control is disabled: {name}");
        }

        switch (control)
        {
            case TextBox textBox:
                textBox.Text = value;
                break;
            case AvaloniaEdit.TextEditor editor:
                editor.Text = value;
                break;
            case ToggleButton toggle:
                if (!TryParseBool(value, out var checkedValue))
                {
                    return Error("value for a toggle must be true/false (or 1/0, on/off, yes/no)");
                }

                toggle.IsChecked = checkedValue;
                break;
            case ComboBox comboBox:
                if (!TrySelectByTextOrIndex(comboBox.Items, value, out var comboIndex))
                {
                    return Error($"no ComboBox item matches '{value}' (by text or index)");
                }

                comboBox.SelectedIndex = comboIndex;
                break;
            case TabControl tabControl:
                if (!TrySelectByTextOrIndex(tabControl.Items, value, out var tabIndex))
                {
                    return Error($"no TabItem matches '{value}' (by header text or index)");
                }

                tabControl.SelectedIndex = tabIndex;
                break;
            case SelectingItemsControl selecting:
                if (int.TryParse(value, out var listIndex) && listIndex >= 0 && listIndex < selecting.ItemCount)
                {
                    selecting.SelectedIndex = listIndex;
                }
                else if (TrySelectByTextOrIndex(selecting.Items, value, out var matchedIndex))
                {
                    selecting.SelectedIndex = matchedIndex;
                }
                else
                {
                    return Error($"value for {selecting.GetType().Name} must match an item text or index 0-{selecting.ItemCount - 1}");
                }

                break;
            default:
                return Error($"set not supported for {control.GetType().Name}: {name}");
        }

        return Ok(new JsonObject { ["name"] = name, ["type"] = control.GetType().Name });
    }

    // key <x:Name> <Key>: raises KeyDown then KeyUp with that Avalonia Key (for example Enter, Escape) on a control.
    private static JsonObject KeyPress(List<string> tokens)
    {
        if (tokens.Count != 3 || !Enum.TryParse<Key>(tokens[2], true, out var key))
        {
            return Error("usage: key <x:Name> <Avalonia Key name, e.g. Enter>");
        }

        if (DeniedNameParts.Any(p => tokens[1].Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return Error("refused: control name is on the deny list");
        }

        var control = FindControl(tokens[1]);
        if (control is null)
        {
            return Error($"control not found: {tokens[1]}");
        }

        control.Focus();
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = control });
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = control });
        return Ok(new JsonObject { ["name"] = tokens[1], ["key"] = key.ToString() });
    }

    // open <x:Name> [close]: opens (or closes) a popup without the mouse: a MenuItem's submenu, a ComboBox drop-down,
    // or the control's ContextMenu. Used to capture popup motion with burst.
    private static JsonObject OpenPopup(List<string> tokens)
    {
        if (tokens.Count is < 2 or > 3)
        {
            return Error("usage: open <x:Name> [close]");
        }

        var control = FindControl(tokens[1]);
        if (control is null)
        {
            return Error($"control not found: {tokens[1]}");
        }

        var open = tokens.Count == 2;
        switch (control)
        {
            case MenuItem item:
                item.IsSubMenuOpen = open;
                break;
            case ComboBox combo:
                combo.IsDropDownOpen = open;
                break;
            case Button { Flyout: { } flyout } btn:
                if (open)
                {
                    flyout.ShowAt(btn);
                }
                else
                {
                    flyout.Hide();
                }

                break;
            default:
                if (control.ContextMenu is not { } menu)
                {
                    return Error("control has no submenu, drop-down or context menu");
                }

                if (open)
                {
                    menu.Open(control);
                }
                else
                {
                    menu.Close();
                }

                break;
        }

        return Ok(new JsonObject { ["name"] = tokens[1], ["open"] = open });
    }

    // iconmode <0-3>: shows the title-bar icon (and its motion) of a system proxy mode without changing the proxy.
    private static JsonObject IconMode(List<string> tokens)
    {
        if (tokens.Count != 2 || !int.TryParse(tokens[1], out var mode) || !Enum.IsDefined(typeof(ESysProxyType), mode))
        {
            return Error("usage: iconmode <0 clear | 1 set | 2 unchanged | 3 pac>");
        }

        if (Lifetime()?.MainWindow is not v2rayN.Desktop.Views.MainWindow main)
        {
            return Error("main window not found");
        }

        main.SetTitleIcon((ESysProxyType)mode);
        return Ok(new JsonObject { ["mode"] = ((ESysProxyType)mode).ToString() });
    }

    // clashui <on|off>: toggles ShowClashUI on MainWindowViewModel so Clash tabs can be inspected without a live tunnel.
    private static JsonObject ClashUi(List<string> tokens)
    {
        if (tokens.Count != 2 || !TryParseBool(tokens[1], out var show))
        {
            return Error("usage: clashui <on|off>");
        }

        if (Lifetime()?.MainWindow is not v2rayN.Desktop.Views.MainWindow { ViewModel: { } vm })
        {
            return Error("main window not found");
        }

        vm.ShowClashUI = show;
        return Ok(new JsonObject { ["showClashUI"] = show });
    }

    // toast <message> [info|success|warning|error]: triggers a bottom-right Ursa toast notification for UI verification.
    private static JsonObject Toast(List<string> tokens)
    {
        if (tokens.Count < 2)
        {
            return Error("usage: toast <message> [info|success|warning|error]");
        }

        if (Lifetime()?.MainWindow is not v2rayN.Desktop.Views.MainWindow main)
        {
            return Error("main window not found");
        }

        var type = Avalonia.Controls.Notifications.NotificationType.Information;
        if (tokens.Count >= 3)
        {
            type = tokens[2].ToLowerInvariant() switch
            {
                "success" => Avalonia.Controls.Notifications.NotificationType.Success,
                "warning" or "warn" => Avalonia.Controls.Notifications.NotificationType.Warning,
                "error" => Avalonia.Controls.Notifications.NotificationType.Error,
                _ => Avalonia.Controls.Notifications.NotificationType.Information,
            };
        }

        main.ShowToast(tokens[1], type);
        return Ok(new JsonObject { ["message"] = tokens[1], ["type"] = type.ToString() });
    }

    private static JsonObject Text(List<string> tokens)
    {
        if (tokens.Count != 2)
        {
            return Error("usage: text <x:Name>");
        }

        var control = FindControl(tokens[1]);
        if (control is null)
        {
            return Error($"control not found: {tokens[1]}");
        }

        var node = Describe(control);
        node.Insert(0, "ok", JsonValue.Create(true));
        return node;
    }

    private static JsonObject Shot(List<string> tokens)
    {
        if (tokens.Count < 2)
        {
            return Error("usage: shot <output.png> [window title text]");
        }

        var path = tokens[1];
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            return Error("shot output must be a .png file");
        }

        var window = FindWindow(string.Join(' ', tokens.Skip(2)));
        if (window is null)
        {
            return Error("window not found");
        }

        if (!window.IsVisible)
        {
            return Error("window is hidden; nothing to render");
        }

        var fullPath = Path.GetFullPath(path);
        using var bitmap = RenderFrame(window, out var renderError);
        if (bitmap is null)
        {
            return Error(renderError);
        }

        var pixelWidth = bitmap.PixelSize.Width;
        var pixelHeight = bitmap.PixelSize.Height;
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        bitmap.Save(fullPath, new PngBitmapEncoderOptions());
        return Ok(new JsonObject
        {
            ["path"] = fullPath,
            ["width"] = pixelWidth,
            ["height"] = pixelHeight,
        });
    }

    // size <width> <height> [window title text]: resizes a window (DIPs), for checking narrow layouts.
    private static JsonObject Size(List<string> tokens)
    {
        if (tokens.Count < 3 || !double.TryParse(tokens[1], out var width) || !double.TryParse(tokens[2], out var height)
            || width is < 200 or > 4000 || height is < 200 or > 4000)
        {
            return Error("usage: size <width 200-4000> <height 200-4000> [window title text]");
        }

        var window = FindWindow(string.Join(' ', tokens.Skip(3)));
        if (window is null)
        {
            return Error("window not found");
        }

        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        return Ok(new JsonObject { ["width"] = width, ["height"] = height, ["minWidth"] = window.MinWidth, ["minHeight"] = window.MinHeight });
    }

    // quit: ends the app through the lifetime directly (no prior AppExitAsync), like an outside shutdown request.
    private static JsonObject Quit()
    {
        Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
        return Ok();
    }

    // dismiss [window title text]: closes open in-window overlays (DialogHost sessions such as backup or check update).
    private static JsonObject Dismiss(List<string> tokens)
    {
        var window = FindWindow(string.Join(' ', tokens.Skip(1)));
        if (window is null)
        {
            return Error("window not found");
        }

        var closed = 0;
        foreach (var host in window.GetVisualDescendants().OfType<DialogHostAvalonia.DialogHost>().Where(h => h.IsOpen).ToList())
        {
            host.CurrentSession?.Close();
            closed++;
        }

        return Ok(new JsonObject { ["closed"] = closed });
    }

    private static JsonObject Close(List<string> tokens)
    {
        var title = string.Join(' ', tokens.Skip(1));
        var lifetime = Lifetime();
        if (lifetime is null)
        {
            return Error("not a classic desktop application");
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            return Error("usage: close <window title text> (the main window cannot be closed)");
        }

        var target = lifetime.Windows.LastOrDefault(w => !ReferenceEquals(w, lifetime.MainWindow)
                                                         && (w.Title ?? string.Empty).Contains(title, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return Error("window not found (the main window cannot be closed)");
        }

        target.Close();
        return Ok(new JsonObject { ["closed"] = target.Title ?? string.Empty });
    }

    // Lists visuals (Border, ContentPresenter, TemplatedControl) that paint a fill or stroke and have square corners.
    // "items": all four corners zero (the test list). "partial": some corners zero and some rounded, which still shows
    // a square corner (for example split spinner buttons). Walks the window's visual tree plus open popup content.
    private static JsonObject Radii(List<string> tokens)
    {
        var window = FindWindow(string.Join(' ', tokens.Skip(1)));
        if (window is null)
        {
            return Error("window not found");
        }

        var roots = new List<Visual> { window };
        var popups = window.GetSelfAndVisualDescendants().OfType<Popup>()
            .Concat(window.GetLogicalDescendants().OfType<Popup>())
            .Distinct();
        foreach (var popup in popups)
        {
            if (popup.IsOpen && popup.Child is { } popupChild)
            {
                roots.Add(popupChild);
            }
        }

        var items = new JsonArray();
        var partial = new JsonArray();
        var seen = new HashSet<Visual>();
        foreach (var root in roots)
        {
            foreach (var visual in root.GetSelfAndVisualDescendants())
            {
                if (!seen.Add(visual))
                {
                    continue;
                }

                var (node, zeroCorners) = SquareItem(visual);
                if (node is null)
                {
                    continue;
                }

                if (zeroCorners == 4)
                {
                    items.Add(node);
                }
                else
                {
                    partial.Add(node);
                }
            }
        }

        return Ok(new JsonObject
        {
            ["window"] = window.Title ?? string.Empty,
            ["count"] = items.Count,
            ["items"] = items,
            ["partialCount"] = partial.Count,
            ["partial"] = partial,
        });
    }

    // Returns the node for a painted, visible, larger-than-12px visual with at least one zero corner; zeroCorners is 0-4.
    private static (JsonObject? Node, int ZeroCorners) SquareItem(Visual visual)
    {
        CornerRadius radius;
        IBrush? fill;
        IBrush? stroke;
        Thickness strokeWidth;
        if (visual is Border border)
        {
            radius = border.CornerRadius;
            fill = border.Background;
            stroke = border.BorderBrush;
            strokeWidth = border.BorderThickness;
        }
        else if (visual is ContentPresenter presenter)
        {
            radius = presenter.CornerRadius;
            fill = presenter.Background;
            stroke = presenter.BorderBrush;
            strokeWidth = presenter.BorderThickness;
        }
        else if (visual is TemplatedControl templated)
        {
            radius = templated.CornerRadius;
            fill = templated.Background;
            stroke = templated.BorderBrush;
            strokeWidth = templated.BorderThickness;
        }
        else
        {
            return (null, 0);
        }

        var zeroCorners = (radius.TopLeft == 0 ? 1 : 0) + (radius.TopRight == 0 ? 1 : 0)
                          + (radius.BottomRight == 0 ? 1 : 0) + (radius.BottomLeft == 0 ? 1 : 0);
        if (zeroCorners == 0)
        {
            return (null, 0);
        }

        var bounds = visual.Bounds;
        if (!visual.IsEffectivelyVisible || bounds.Width <= 12 || bounds.Height <= 12)
        {
            return (null, 0);
        }

        var hasFill = PaintsSomething(fill);
        var hasStroke = PaintsSomething(stroke) && strokeWidth.Left + strokeWidth.Top + strokeWidth.Right + strokeWidth.Bottom > 0;
        if (!hasFill && !hasStroke)
        {
            return (null, 0);
        }

        var name = (visual as Control)?.Name;
        var node = new JsonObject
        {
            ["type"] = visual.GetType().Name,
            ["name"] = string.IsNullOrEmpty(name) ? null : name,
            ["templatedParentType"] = (visual as StyledElement)?.TemplatedParent?.GetType().Name,
            ["bounds"] = $"{bounds.X:0.#},{bounds.Y:0.#} {bounds.Width:0.#}x{bounds.Height:0.#}",
            ["corners"] = $"{radius.TopLeft:0.#} {radius.TopRight:0.#} {radius.BottomRight:0.#} {radius.BottomLeft:0.#}",
            ["fill"] = hasFill,
            ["stroke"] = hasStroke,
        };
        return (node, zeroCorners);
    }

    private static bool PaintsSomething(IBrush? brush)
    {
        return brush switch
        {
            null => false,
            ISolidColorBrush solid => solid.Color.A > 0 && solid.Opacity > 0,
            _ => brush.Opacity > 0,
        };
    }

    #endregion Commands

    #region Click helpers

    private static void ClickCommandSource(Control control, RoutedEvent<RoutedEventArgs> clickEvent, ICommandSource source)
    {
        var args = new RoutedEventArgs(clickEvent);
        control.RaiseEvent(args);
        if (args.Handled || source.Command is null)
        {
            return;
        }

        if (source.Command.CanExecute(source.CommandParameter))
        {
            source.Command.Execute(source.CommandParameter);
        }
    }

    private static bool TryParseBool(string value, out bool result)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "on":
            case "yes":
                result = true;
                return true;
            case "false":
            case "0":
            case "off":
            case "no":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    // Exact text match wins; a plain integer falls back to an index.
    private static bool TrySelectByTextOrIndex(IEnumerable<object?> items, string value, out int index)
    {
        var list = items.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(DisplayText(list[i]), value, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                return true;
            }
        }

        if (int.TryParse(value, out var parsed) && parsed >= 0 && parsed < list.Count)
        {
            index = parsed;
            return true;
        }

        index = -1;
        return false;
    }

    #endregion Click helpers

    #region Tree and state

    private sealed class TreeBudget
    {
        public int Count { get; set; }
        public bool Truncated { get; set; }
    }

    private static JsonObject BuildNode(Control control, int level, int maxDepth, TreeBudget budget, HashSet<object> visited)
    {
        budget.Count++;
        var node = Describe(control);
        if (level >= maxDepth)
        {
            return node;
        }

        var children = new JsonArray();
        foreach (var child in ChildrenOf(control))
        {
            if (!visited.Add(child))
            {
                continue;
            }

            if (budget.Count >= MaxTreeNodes)
            {
                budget.Truncated = true;
                break;
            }

            children.Add(BuildNode(child, level + 1, maxDepth, budget, visited));
        }

        if (children.Count > 0)
        {
            node["children"] = children;
        }

        return node;
    }

    // Common description used by tree and text.
    private static JsonObject Describe(Control control)
    {
        var node = new JsonObject
        {
            ["type"] = control.GetType().Name,
            ["name"] = string.IsNullOrEmpty(control.Name) ? null : control.Name,
            ["visible"] = control.IsVisible,
            ["enabled"] = control.IsEnabled,
        };

        var masked = IsMaskedControl(control);
        switch (control)
        {
            case AvaloniaEdit.TextEditor editor:
                node["text"] = editor.Text ?? string.Empty;
                break;
            case TextBox textBox:
                node["text"] = masked ? "***" : textBox.Text ?? string.Empty;
                break;
            case TextBlock textBlock:
                node["text"] = masked ? "***" : textBlock.Text ?? string.Empty;
                break;
            case ToggleButton toggle:
                node["checked"] = toggle.IsChecked == true;
                node["text"] = MaskIfNeeded(DisplayText(toggle.Content), masked);
                break;
            case ComboBox comboBox:
                node["selectedIndex"] = comboBox.SelectedIndex;
                node["text"] = MaskIfNeeded(DisplayText(comboBox.SelectedItem), masked);
                break;
            case TabControl tabControl:
                node["selectedIndex"] = tabControl.SelectedIndex;
                node["text"] = MaskIfNeeded(DisplayText(tabControl.SelectedItem), masked);
                break;
            case MenuItem menuItem:
                node["text"] = MaskIfNeeded(DisplayText(menuItem.Header), masked);
                break;
            case SelectingItemsControl selecting:
                node["selectedIndex"] = selecting.SelectedIndex;
                node["text"] = MaskIfNeeded(DisplayText(selecting.SelectedItem), masked);
                break;
            case Expander expander:
                node["expanded"] = expander.IsExpanded;
                node["text"] = MaskIfNeeded(DisplayText(expander.Header, deep: true), masked);
                break;
            case TabItem tabItem:
                node["selected"] = tabItem.IsSelected;
                node["text"] = MaskIfNeeded(DisplayText(tabItem.Header), masked);
                break;
            case ComboBoxItem comboItem:
                node["selected"] = comboItem.IsSelected;
                node["text"] = MaskIfNeeded(DisplayText(comboItem.Content), masked);
                break;
            case Ursa.Controls.SelectionListItem selectionItem:
                node["selected"] = selectionItem.IsSelected;
                node["text"] = MaskIfNeeded(DisplayText(selectionItem.Content), masked);
                break;
            case TabStripItem tabStripItem:
                node["selected"] = tabStripItem.IsSelected;
                node["text"] = MaskIfNeeded(DisplayText(tabStripItem.Content), masked);
                break;
            case ContentControl contentControl:
                // Button content may be a panel of icon + text; other containers are not joined to avoid repeating subtrees.
                var text = DisplayText(contentControl.Content, deep: control is Button);
                if (text is not null)
                {
                    node["text"] = MaskIfNeeded(text, masked);
                }

                break;
        }

        return node;
    }

    private static string? MaskIfNeeded(string? text, bool masked)
    {
        return text is null ? null : masked ? "***" : text;
    }

    // Best-effort plain text for a header/content/item object.
    private static string? DisplayText(object? item, bool deep = false)
    {
        switch (item)
        {
            case null:
                return null;
            case string s:
                return s;
            case int i:
                return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case v2rayN.Desktop.Views.ThemeOption themeOpt:
                return themeOpt.Value;
            case SubItem sub:
                return sub.Remarks;
            case TextBlock tb:
                return tb.Text;
            case ComboBoxItem cbi:
                return DisplayText(cbi.Content);
            case TabItem ti:
                return DisplayText(ti.Header);
            case ContentControl cc:
                return DisplayText(cc.Content);
            case Panel panel when deep:
                var parts = panel.Children.Select(child => DisplayText(child, deep: true)).Where(p => !string.IsNullOrEmpty(p)).ToArray();
                return parts.Length == 0 ? null : string.Join(' ', parts);
            default:
                return null;
        }
    }

    private static bool IsMaskedControl(Control control)
    {
        if (control is TextBox textBox && textBox.PasswordChar != '\0')
        {
            return true;
        }

        var name = control.Name ?? string.Empty;
        return MaskedNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDeniedName(string name)
    {
        return DeniedNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<Control> ChildrenOf(Control control)
    {
        foreach (var logical in control.GetLogicalChildren())
        {
            if (logical is Control c)
            {
                yield return c;
            }
        }

        if (control is ItemsControl items)
        {
            foreach (var item in items.Items)
            {
                if (item is Control c)
                {
                    yield return c;
                }
            }
        }

        if (control is ContentControl content && content.Content is Control contentControl)
        {
            yield return contentControl;
        }

        if (control is Decorator decorator && decorator.Child is Control child)
        {
            yield return child;
        }

        // A button's flyout content is not part of the window's trees even while open; expose it under its button.
        if (control is Button { Flyout: Flyout { Content: Control flyoutContent } })
        {
            yield return flyoutContent;
        }
    }

    #endregion Tree and state

    #region Lookup

    private static IClassicDesktopStyleApplicationLifetime? Lifetime()
    {
        return Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
    }

    // Empty filter means the main window; otherwise the first window whose title contains the text.
    private static Window? FindWindow(string titleFilter)
    {
        var lifetime = Lifetime();
        if (lifetime is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(titleFilter))
        {
            return lifetime.MainWindow;
        }

        return lifetime.Windows.LastOrDefault(w => !ReferenceEquals(w, lifetime.MainWindow)
                                                   && (w.Title ?? string.Empty).Contains(titleFilter, StringComparison.OrdinalIgnoreCase))
               ?? lifetime.Windows.LastOrDefault(w => (w.Title ?? string.Empty).Contains(titleFilter, StringComparison.OrdinalIgnoreCase));
    }

    // Searches all windows (main window first) through the logical tree plus item/content children.
    private static Control? FindControl(string name)
    {
        var lifetime = Lifetime();
        if (lifetime is null)
        {
            return null;
        }

        var roots = new List<Window>();
        roots.AddRange(lifetime.Windows.Where(w => !ReferenceEquals(w, lifetime.MainWindow) && w.IsVisible).Reverse());
        if (lifetime.MainWindow is { } main)
        {
            roots.Add(main);
        }

        roots.AddRange(lifetime.Windows.Where(w => !ReferenceEquals(w, lifetime.MainWindow) && !w.IsVisible));

        foreach (var root in roots)
        {
            var found = WalkAll(root).FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                return found;
            }

            // In-window overlays (DialogHost sessions) are reached only through the visual tree.
            found = root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                return found;
            }

            // Items of context menus that are not open (the first visible owner wins).
            found = root.GetVisualDescendants().OfType<Control>()
                .Where(c => c.ContextMenu is not null && c.IsEffectivelyVisible)
                .SelectMany(c => c.ContextMenu!.Items.OfType<Control>().SelectMany(i => i.GetLogicalDescendants().OfType<Control>().Prepend(i)))
                .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                return found;
            }

            // Flyout and dropdown content lives in a separate popup root that the window's logical tree does not reach.
            var popups = root.GetSelfAndVisualDescendants().OfType<Popup>()
                .Concat(root.GetLogicalDescendants().OfType<Popup>())
                .Distinct();
            foreach (var popup in popups)
            {
                if (popup.IsOpen && popup.Child is Control popupChild)
                {
                    found = WalkAll(popupChild).FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (found is not null)
                    {
                        return found;
                    }
                }
            }
        }

        return null;
    }

    private static IEnumerable<Control> WalkAll(Control root)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Control>();
        stack.Push(root);
        visited.Add(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;

            foreach (var child in ChildrenOf(current).Reverse())
            {
                if (visited.Add(child))
                {
                    stack.Push(child);
                }
            }
        }
    }

    #endregion Lookup

    #region Parsing and responses

    // Splits on whitespace; double quotes group words. Backslashes are literal (Windows paths).
    private static List<string> Tokenize(string line)
    {
        var result = new List<string>();
        var sb = new System.Text.StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        foreach (var ch in line)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(ch))
            {
                if (hasToken)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                    hasToken = false;
                }

                continue;
            }

            sb.Append(ch);
            hasToken = true;
        }

        if (inQuotes)
        {
            throw new FormatException("unterminated double quote");
        }

        if (hasToken)
        {
            result.Add(sb.ToString());
        }

        return result;
    }

    private static JsonObject Ok(JsonObject? body = null)
    {
        body ??= new JsonObject();
        body.Insert(0, "ok", JsonValue.Create(true));
        return body;
    }

    private static JsonObject Error(string message)
    {
        return new JsonObject
        {
            ["ok"] = false,
            ["error"] = message,
        };
    }

    #endregion Parsing and responses
}
