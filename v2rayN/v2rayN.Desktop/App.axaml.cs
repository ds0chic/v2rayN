using Avalonia.Controls.Notifications;
using Avalonia.VisualTree;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Manager;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        Dispatcher.UIThread.UnhandledException += Dispatcher_UnhandledException;

        // fork: the DataGrid header template sets its hover border's CornerRadius inline, which no style can override.
        // Same for the row background (hover / selected / active tint).
        Control.LoadedEvent.AddClassHandler<DataGridRow>((row, _) =>
        {
            foreach (var border in row.GetVisualDescendants().OfType<Border>())
            {
                if (border.Name == "BackgroundBorder")
                {
                    border.CornerRadius = new CornerRadius(8);
                }
            }
        });
        // fork: the stock toast scales/rises in; replace it with a plain horizontal slide (local values beat every style).
        Avalonia.Controls.Primitives.TemplatedControl.TemplateAppliedEvent.AddClassHandler<NotificationCard>((c, _) =>
        {
            var off = Avalonia.Media.Transformation.TransformOperations.Parse("translateX(520px)");
            var on = Avalonia.Media.Transformation.TransformOperations.Parse("translateX(0px)");
            c.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(220),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                },
            };
            c.RenderTransform = off;
            c.Loaded += (_, _) => DispatcherTimer.RunOnce(() => c.RenderTransform = on, TimeSpan.FromMilliseconds(30));
            c.GetObservable(NotificationCard.IsClosingProperty).Subscribe(closing =>
            {
                if (closing)
                {
                    c.RenderTransform = off;
                }
            });
        });
        Avalonia.Controls.Primitives.TemplatedControl.TemplateAppliedEvent.AddClassHandler<Window>((w, _) => CdsChrome.Attach(w));
        Control.LoadedEvent.AddClassHandler<DataGridColumnHeader>((header, _) =>
        {
            foreach (var border in header.GetVisualDescendants().OfType<Border>())
            {
                if (border.Name == "HeaderBackground")
                {
                    border.CornerRadius = new CornerRadius(8);
                }
            }
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Posted so each window has already updated its ActualThemeVariant when the title bar is read.
        ActualThemeVariantChanged += (_, _) => Dispatcher.UIThread.Post(DarkTitleBarHelper.ApplyToAllWindows, DispatcherPriority.Background);
        StartupTiming.Mark("FrameworkInitialize");

        var viewLocator = SimpleViewLocator.Instance;
        DataTemplates.Add(viewLocator);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (!Design.IsDesignMode)
            {
                AppManager.Instance.InitComponents();
                StartupTiming.Mark("InitComponents");
                DataContext = StatusBarViewModel.Instance;
                if (TrayIcon.GetIcons(this)?.FirstOrDefault()?.Menu is { } trayMenu)
                {
                    TrayMenuManager.Attach(StatusBarViewModel.Instance, trayMenu);
                }
            }

            var mainWindowViewModel = new MainWindowViewModel();
            var mainWindow = (MainWindow)viewLocator.Build(mainWindowViewModel);
            mainWindow.ViewModel = mainWindowViewModel;
            desktop.MainWindow = mainWindow;
            // fork diag: who ends the app (TUN crash hunt)
            desktop.ShutdownRequested += (_, e) => Logging.SaveLog($"[diag] lifetime ShutdownRequested{Environment.NewLine}{Environment.StackTrace}");
            desktop.Exit += (_, e) => Logging.SaveLog($"[diag] lifetime Exit, code={e.ApplicationExitCode}");
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Logging.SaveLog("[diag] ProcessExit");
            Dispatcher.UIThread.UnhandledException += (_, e) => Logging.SaveLog("[diag] UIThread.UnhandledException", e.Exception);
            StartupTiming.Mark("MainWindowCreated");
            Dispatcher.UIThread.Post(StartupTiming.Flush, DispatcherPriority.ApplicationIdle);
            AiAutomation.Start();

            if (OperatingSystem.IsMacOS())
            {
                Current?.TryGetFeature<IActivatableLifetime>()?.Activated += OnMacOSActivated;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    #region MacOS Activation

    private void OnMacOSActivated(object? sender, ActivatedEventArgs args)
    {
        if (args.Kind != ActivationKind.Reopen)
        {
            return;
        }

        if ((ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mainWindow)
        {
            return;
        }

        var isMiniaturized = MacAppUtils.IsWindowMiniaturized(mainWindow);

        Dispatcher.UIThread.Post(() =>
        {
            if (isMiniaturized)
            {
                RestoreMacOSAccessoryPolicyAfterMiniaturize(mainWindow);
                mainWindow.ShowHideWindow(true);
                return;
            }

            if (!ConfigTextHandler.Config.UiItem.MacOSShowInDock)
            {
                MacAppUtils.SetActivationPolicyAccessory();
            }

            mainWindow.ShowHideWindow(true);
        });
    }

    private static void RestoreMacOSAccessoryPolicyAfterMiniaturize(MainWindow mainWindow)
    {
        if (ConfigTextHandler.Config.UiItem.MacOSShowInDock)
        {
            return;
        }

        mainWindow
            .GetObservable(Window.WindowStateProperty)
            .Skip(1)
            .Where(state => state != WindowState.Minimized)
            .Take(1)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => QueueMacOSAccessoryPolicyRestore(mainWindow));
    }

    private static void QueueMacOSAccessoryPolicyRestore(MainWindow mainWindow)
    {
        // AppKit may keep isMiniaturized set until the Dock restore animation finishes.
        DispatcherTimer.RunOnce(() => RestoreMacOSAccessoryPolicy(mainWindow), TimeSpan.FromMilliseconds(300));
    }

    private static void RestoreMacOSAccessoryPolicy(MainWindow mainWindow)
    {
        if (ConfigTextHandler.Config.UiItem.MacOSShowInDock || MacAppUtils.IsWindowMiniaturized(mainWindow))
        {
            return;
        }

        MacAppUtils.SetActivationPolicyAccessory();
        mainWindow.Activate();
        mainWindow.Focus();
    }

    #endregion MacOS Activation

    #region App Event

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject != null)
        {
            Logging.SaveLog("CurrentDomain_UnhandledException", (Exception)e.ExceptionObject);
        }
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logging.SaveLog("TaskScheduler_UnobservedTaskException", e.Exception);
    }

    private void Dispatcher_UnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // An unhandled exception escaping a dispatcher operation on the UI thread
        // terminates the process (SIGABRT on macOS). This is observed when the Mac
        // sleeps/wakes: shutdown- and startup-time callbacks throw while the app is
        // already closing or not fully initialized. Log and keep the process alive.
        try
        {
            Logging.SaveLog("Dispatcher_UnhandledException", e.Exception);
        }
        catch
        {
            // Ignore logging failures
        }
        e.Handled = true;
    }

    private async void MenuAddServerViaClipboardClick(object? sender, EventArgs e)
    {
        try
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: not null })
            {
                AppEvents.AddServerViaClipboardRequested.Publish();
                await Task.Delay(1000);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("MenuAddServerViaClipboardClick", ex);
        }
    }

    private async void MenuExit_Click(object? sender, EventArgs e)
    {
        await AppManager.Instance.AppExitAsync(false);
        AppManager.Instance.Shutdown(true);
    }

    #endregion App Event
}
