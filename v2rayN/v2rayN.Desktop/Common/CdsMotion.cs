using Avalonia.Animation.Easings;
using Avalonia.Controls.Primitives;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;

namespace v2rayN.Desktop.Common;

/// <summary>
/// fork: GPU-composited motion (off-UI-thread at native VSync refresh rate via Avalonia Composition) and scroll-edge fade masks.
/// </summary>
public static class CdsMotion
{
    private static readonly SplineEasing EaseOutQuint = new(0.16, 1, 0.3, 1);
    private static readonly SplineEasing EaseEnter = new(0.22, 1, 0.36, 1);
    private static readonly SplineEasing EaseExit = new(0.4, 0, 1, 1);
    private static bool _initialized;

    /// <summary>
    /// Registers global off-UI-thread GPU compositor animations for Ursa toasts, popups/menus/flyouts, overlay cards, and empty states.
    /// Runs entirely on Avalonia's render/compositor thread with zero layout invalidations.
    /// </summary>
    public static void InitializeGpuMotion()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;

        // 1. Bottom-right Ursa NotificationCard: GPU implicit stack glide + GPU enter/exit slide & fade
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<Ursa.Controls.NotificationCard>((card, e) =>
        {
            TextOptions.SetTextOptions(card, new TextOptions { TextRenderingMode = TextRenderingMode.Antialias });
            var surface = e.NameScope.Find<Border>("PART_MotionWrapper") ?? e.NameScope.Find<Border>("PART_RootBorder");
            if (surface is null)
            {
                return;
            }

            void PlayToastEnter()
            {
                if (ElementComposition.GetElementVisual(card) is { } cardComp)
                {
                    var compositor = cardComp.Compositor;
                    var offsetAnim = compositor.CreateVector3DKeyFrameAnimation();
                    offsetAnim.Target = "Offset";
                    offsetAnim.InsertExpressionKeyFrame(1.0f, "this.FinalValue", EaseOutQuint);
                    offsetAnim.Duration = TimeSpan.FromMilliseconds(260);
                    var implicitAnimations = compositor.CreateImplicitAnimationCollection();
                    implicitAnimations["Offset"] = offsetAnim;
                    cardComp.ImplicitAnimations = implicitAnimations;
                }

                PlayGpuSlideFade(surface, fromOffset: new Vector3D(44, 6, 0), toOffset: default, fromOpacity: 0f, toOpacity: 1f,
                    moveMs: 260, fadeMs: 180, EaseOutQuint);
            }

            if (card.IsAttachedToVisualTree())
            {
                PlayToastEnter();
            }
            else
            {
                void OnAttached(object? s, VisualTreeAttachmentEventArgs _)
                {
                    card.AttachedToVisualTree -= OnAttached;
                    PlayToastEnter();
                }
                card.AttachedToVisualTree += OnAttached;
            }

            card.GetObservable(Ursa.Controls.MessageCard.IsClosingProperty).Subscribe(closing =>
            {
                if (closing && surface.IsAttachedToVisualTree())
                {
                    PlayGpuSlideFade(surface, fromOffset: default, toOffset: new Vector3D(36, 0, 0), fromOpacity: 1f, toOpacity: 0f,
                        moveMs: 200, fadeMs: 170, EaseExit);
                }
            });
        });

        // 2. Popups (ContextMenu, MenuFlyoutPresenter, FlyoutPresenter): GPU rise & fade on inner border (zero Margin layout thrash)
        AttachPopupPresenterGpuEnter<ContextMenu>();
        AttachPopupPresenterGpuEnter<MenuFlyoutPresenter>();
        AttachPopupPresenterGpuEnter<FlyoutPresenter>();

        // 3. DialogHost overlay cards & empty-state blocks: GPU rise & fade (zero Padding layout thrash)
        Control.LoadedEvent.AddClassHandler<Border>((border, _) =>
        {
            if (border.IsVisible && (border.Classes.Contains("overlayCard") || border.Classes.Contains("emptyState")))
            {
                PlayGpuSlideFade(border, fromOffset: new Vector3D(0, 10, 0), toOffset: default, fromOpacity: 0f, toOpacity: 1f,
                    moveMs: 240, fadeMs: 180, EaseOutQuint);
            }
        });
        Visual.IsVisibleProperty.Changed.AddClassHandler<Border>((border, e) =>
        {
            if (e.NewValue is true
                && border.IsAttachedToVisualTree()
                && (border.Classes.Contains("overlayCard") || border.Classes.Contains("emptyState")))
            {
                PlayGpuSlideFade(border, fromOffset: new Vector3D(0, 10, 0), toOffset: default, fromOpacity: 0f, toOpacity: 1f,
                    moveMs: 240, fadeMs: 180, EaseOutQuint);
            }
        });
    }

    private static void AttachPopupPresenterGpuEnter<TPresenter>() where TPresenter : TemplatedControl
    {
        Control.LoadedEvent.AddClassHandler<TPresenter>((presenter, _) =>
        {
            var inner = presenter.GetVisualChildren().OfType<Border>().FirstOrDefault();
            if (inner is not null)
            {
                PlayGpuSlideFade(inner, fromOffset: new Vector3D(0, 6, 0), toOffset: default, fromOpacity: 0f, toOpacity: 1f,
                    moveMs: 185, fadeMs: 145, EaseOutQuint);
            }
        });
    }

    private static void PlayGpuSlideFade(
        Visual target,
        Vector3D fromOffset,
        Vector3D toOffset,
        float fromOpacity,
        float toOpacity,
        int moveMs,
        int fadeMs,
        SplineEasing easing)
    {
        if (ElementComposition.GetElementVisual(target) is not { } comp)
        {
            return;
        }

        var compositor = comp.Compositor;
        comp.Translation = toOffset;
        comp.Opacity = toOpacity;

        var move = compositor.CreateVector3DKeyFrameAnimation();
        move.Target = "Translation";
        move.InsertKeyFrame(0f, fromOffset);
        move.InsertKeyFrame(1f, toOffset, easing);
        move.Duration = TimeSpan.FromMilliseconds(moveMs);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0f, fromOpacity);
        fade.InsertKeyFrame(1f, toOpacity, EaseEnter);
        fade.Duration = TimeSpan.FromMilliseconds(fadeMs);

        comp.StartAnimation("Translation", move);
        comp.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// Fades the top / bottom 28 px of <paramref name="target"/> to transparent, but only on the side that still has
    /// content to scroll to.
    /// </summary>
    private static void ApplyFadeMask(Control target, double offset, double max)
    {
        var h = target.Bounds.Height;
        if (h < 80 || max <= 1)
        {
            target.OpacityMask = null;
            return;
        }

        var f = 28.0 / h;
        var top = offset > 1;
        var bottom = offset < max - 1;
        if (!top && !bottom)
        {
            target.OpacityMask = null;
            return;
        }

        // open-claude-ui 7-stop perceptual mask over the 28 px fade (cds-theme.css, --cds-scroll-fade-size)
        double[] pos = { 0, 0.15, 0.3, 0.45, 0.6, 0.75, 0.87, 1 };
        double[] alpha = { 0, 0.05, 0.15, 0.3, 0.5, 0.7, 0.85, 1 };
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        for (var i = 0; i < pos.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)((top ? alpha[i] : 1) * 255), 0, 0, 0), pos[i] * f));
        }

        for (var i = 0; i < pos.Length; i++)
        {
            var j = pos.Length - 1 - i;
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)((bottom ? alpha[j] : 1) * 255), 0, 0, 0), 1 - pos[j] * f));
        }

        target.OpacityMask = brush;
    }

    public static void AttachScrollFade(ScrollViewer sv, Control target)
    {
        void Update() => ApplyFadeMask(target, sv.Offset.Y, Math.Max(0, sv.Extent.Height - sv.Viewport.Height));
        sv.ScrollChanged += (_, _) => Update();
        target.SizeChanged += (_, _) => Update();
    }

    public static void AttachScrollFade(DataGrid grid)
    {
        ScrollBar? bar = null;
        Control? rows = null;

        void Update()
        {
            if (bar is null || rows is null)
            {
                return;
            }

            ApplyFadeMask(rows, bar.Value, bar.Maximum);
        }

        void Hook()
        {
            bar = grid.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
            rows = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
            if (bar is null || rows is null)
            {
                return;
            }

            bar.GetObservable(RangeBase.ValueProperty).Subscribe(_ => Update());
            bar.GetObservable(RangeBase.MaximumProperty).Subscribe(_ => Update());
            rows.SizeChanged += (_, _) => Update();
            Update();
        }

        grid.Loaded += (_, _) => Dispatcher.UIThread.Post(Hook, DispatcherPriority.Loaded);
    }
}
