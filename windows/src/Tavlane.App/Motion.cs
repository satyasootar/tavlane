using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.UI.ViewManagement;

namespace Tavlane.App;

/// <summary>
/// The app's movements (OB-47). All of them are drawn by the compositor and touch only Opacity,
/// Translation, Scale, and Rotation, so nothing is measured again while something moves and the
/// app stays smooth while the UI thread is busy. Never animate Width, Height, Margin, or a
/// GridLength. Each method checks <see cref="Enabled"/> first and sets the end state when it is
/// false. A new movement starts from where the last one is (no first key frame), so quick clicks
/// never jump; none delays an action: what was asked for is done before it starts.
/// </summary>
internal static class Motion
{
    private static readonly UISettings Settings = new();
    private static readonly AccessibilitySettings Accessibility = new();
    private static bool? system;
    private static Compositor? easedFor;
    private static CubicBezierEasingFunction? ease;
    private static readonly List<WeakReference<UIElement>> LiveDots = new();
    private static bool paused;

    static Motion()
    {
        // Asked once and kept until Windows says it changed. High contrast is heard as a change of the
        // system's colors: AccessibilitySettings.HighContrastChanged needs a CoreWindow, which a desktop
        // app doesn't have, and throws (0x80070490) in this constructor, which would end the app at start.
        Settings.AnimationsEnabledChanged += (_, _) => system = null;
        Settings.ColorValuesChanged += (_, _) => system = null;
    }

    /// The app's own setting (Settings › Appearance › Animations), on by default.
    public static bool Allowed { get; set; } = true;

    public static bool Enabled => Allowed && (system ??= Settings.AnimationsEnabled && !Accessibility.HighContrast);

    private static long lastKey = -1000;

    /// <summary>
    /// What a key starts does not move: search opens, a view changes, a panel closes at once, since
    /// people do that all day. True for a moment after a key press, until the pointer is pressed
    /// (<see cref="Cursors.Watch"/> tells both).
    /// </summary>
    public static bool ByKeys => Environment.TickCount64 - lastKey < 300;

    public static void KeyPressed() => lastKey = Environment.TickCount64;
    public static void PointerPressed() => lastKey = -1000;

    /// Whether an action that starts now is to be seen moving.
    public static bool Moves => Enabled && !ByKeys;

    /// How long a movement takes. One a key started still goes through the compositor, in one frame:
    /// a value set beside an animation that has run would not be seen.
    private static TimeSpan Time(int milliseconds) => TimeSpan.FromMilliseconds(ByKeys ? 1 : milliseconds);

    /// The one curve of the app, (0.16, 1, 0.3, 1), made once for the compositor.
    private static CubicBezierEasingFunction Ease(Compositor compositor)
    {
        if (ease is null || !ReferenceEquals(easedFor, compositor))
        {
            easedFor = compositor;
            ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        }
        return ease;
    }

    private static Compositor Compositor => CompositionTarget.GetCompositorForCurrentThread();

    private static Vector3 Rest(UIElement element) => new(0, 0, element.Translation.Z);

    /// Moves Translation to `to` from where it is, or from `from` when one is given.
    private static void Move(UIElement element, Vector3 to, int milliseconds, Vector3? from = null)
    {
        var compositor = Compositor;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.Target = "Translation";
        if (from is { } start && !ByKeys) move.InsertKeyFrame(0, start);
        move.InsertKeyFrame(1, to, Ease(compositor));
        move.Duration = Time(milliseconds);
        element.StartAnimation(move);
    }

    private static void Fade(UIElement element, float to, int milliseconds, float? from = null)
    {
        var compositor = Compositor;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        if (from is { } start && !ByKeys) fade.InsertKeyFrame(0, start);
        fade.InsertKeyFrame(1, to, Ease(compositor));
        fade.Duration = Time(milliseconds);
        element.StartAnimation(fade);
    }

    private static void Size(FrameworkElement element, float to, int milliseconds, float? from = null)
    {
        var compositor = Compositor;
        // Before its first layout an element has no size yet: the one it was given stands in.
        var width = element.ActualWidth > 0 || double.IsNaN(element.Width) ? element.ActualWidth : element.Width;
        var height = element.ActualHeight > 0 || double.IsNaN(element.Height) ? element.ActualHeight : element.Height;
        element.CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0);
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Target = "Scale";
        if (from is { } start && !ByKeys) scale.InsertKeyFrame(0, new Vector3(start, start, 1));
        scale.InsertKeyFrame(1, new Vector3(to, to, 1), Ease(compositor));
        scale.Duration = Time(milliseconds);
        element.StartAnimation(scale);
    }

    /// Enter: a page's or a tab's content rises 6 px and fades in, 160 ms.
    public static void Enter(UIElement element)
    {
        if (!Enabled) return;
        Move(element, Rest(element), 160, Rest(element) + new Vector3(0, 6, 0));
        Fade(element, 1, 160, 0);
    }

    /// <summary>
    /// PanelIn: the task panel or a side sheet comes 24 px from the right and fades in, 200 ms.
    /// `resume` when it was still on its way out: then it turns back from where it is.
    /// </summary>
    public static void PanelIn(UIElement element, bool resume = false)
    {
        if (!Enabled)
        {
            element.Translation = Rest(element);
            element.Opacity = 1;
            return;
        }
        Move(element, Rest(element), 200, resume ? null : Rest(element) + new Vector3(24, 0, 0));
        Fade(element, 1, 200, resume ? null : 0);
    }

    /// PanelOut: the same, reversed, 140 ms. `completed` runs when it is out, or at once with animations off.
    public static void PanelOut(UIElement element, Action? completed = null)
    {
        if (!Enabled)
        {
            completed?.Invoke();
            return;
        }
        var batch = Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Move(element, Rest(element) + new Vector3(24, 0, 0), 140);
        Fade(element, 0, 140);
        if (completed is not null) batch.Completed += (_, _) => completed();
        batch.End();
    }

    /// <summary>
    /// A menu or a popover that opens by our own movement and not the system's: a menu fades in,
    /// 100 ms, and a popover comes with PopIn. Its frame moves, not only what is in it.
    /// </summary>
    public static T Opens<T>(T flyout) where T : FlyoutBase
    {
        flyout.AreOpenCloseAnimationsEnabled = false;
        // In the window, not in one of its own: that one would not have the app's text size.
        flyout.ShouldConstrainToRootBounds = true;
        flyout.Opened += (_, _) => MainWindow.MenuOpen?.Invoke(flyout, true);
        flyout.Closed += (_, _) => MainWindow.MenuOpen?.Invoke(flyout, false);
        flyout.Opened += (_, _) =>
        {
            DependencyObject? at = flyout is MenuFlyout menu ? menu.Items.FirstOrDefault(item => item.Visibility == Visibility.Visible) : (flyout as Flyout)?.Content;
            while (at is not (null or MenuFlyoutPresenter or FlyoutPresenter)) at = VisualTreeHelper.GetParent(at);
            if (!Enabled || at is not FrameworkElement frame) return;
            if (frame is MenuFlyoutPresenter) Fade(frame, 1, 100, 0);
            else PopIn(frame);
        };
        return flyout;
    }

    /// PopIn: a popover or dialog grows from 0.97, drops 4 px into place, and fades in, 140 ms.
    public static void PopIn(FrameworkElement element)
    {
        if (!Enabled) return;
        Size(element, 1, 140, 0.97f);
        Move(element, Rest(element), 140, Rest(element) + new Vector3(0, -4, 0));
        Fade(element, 1, 140, 0);
    }

    /// Arrive: a new frame on the design canvas grows from 0.96 and fades in where it is, 140 ms.
    public static void Arrive(FrameworkElement element, float from = 0.96f)
    {
        if (!Enabled) return;
        Size(element, 1, 140, from);
        Fade(element, 1, 140, 0);
    }

    /// Lift: a card that is picked up grows to 1.02, 140 ms; `up` false sets it down, level (`Tilt`).
    public static void Lift(FrameworkElement element, bool up)
    {
        if (!Enabled)
        {
            element.Scale = Vector3.One;
            element.Rotation = 0;
            return;
        }
        Size(element, up ? 1.02f : 1, 140);
        if (!up) Tilt(element, 0, 140);
    }

    /// Tilt: a card in the air leans to `degrees` from how it leans now.
    public static void Tilt(UIElement element, float degrees, int milliseconds)
    {
        if (!Enabled) return;
        var tilt = Compositor.CreateScalarKeyFrameAnimation();
        tilt.Target = "Rotation";
        tilt.InsertKeyFrame(1, degrees, Ease(Compositor));
        tilt.Duration = Time(milliseconds);
        element.StartAnimation(tilt);
    }

    /// Turn: an element turns to `degrees` about its middle (a fold's chevron), 160 ms.
    public static void Turn(FrameworkElement element, float degrees, int milliseconds = 160)
    {
        var width = double.IsNaN(element.Width) ? element.ActualWidth : element.Width;
        var height = double.IsNaN(element.Height) ? element.ActualHeight : element.Height;
        element.CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0);
        if (!Enabled)
        {
            element.Rotation = degrees;
            return;
        }
        var compositor = Compositor;
        var turn = compositor.CreateScalarKeyFrameAnimation();
        turn.Target = "Rotation";
        turn.InsertKeyFrame(1, degrees, Ease(compositor));
        turn.Duration = Time(milliseconds);
        element.StartAnimation(turn);
    }

    /// <summary>
    /// MakeRoom: from now on, when layout gives the element another place, it glides there from
    /// its old one in 180 ms. Attach after the first layout, or every item flies in from the corner
    /// as a page opens, and <see cref="HoldRoom"/> while the user scrolls or resizes the window.
    /// </summary>
    public static void MakeRoom(UIElement element)
    {
        if (!Enabled) return;
        var compositor = Compositor;
        var glide = compositor.CreateVector3KeyFrameAnimation();
        glide.Target = "Offset";
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", Ease(compositor));
        glide.Duration = Time(180);
        var implicitMoves = compositor.CreateImplicitAnimationCollection();
        implicitMoves["Offset"] = glide;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element).ImplicitAnimations = implicitMoves;
    }

    /// Takes MakeRoom off again: places are taken at once.
    public static void HoldRoom(UIElement element) =>
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element).ImplicitAnimations = null;

    /// <summary>
    /// Layout has just moved the element by (-x, -y): it starts where it was and glides to its new
    /// place, `milliseconds` long. The start counts from wherever an earlier glide has it now.
    /// </summary>
    public static void Settle(UIElement element, float x, float y = 0, int milliseconds = 180)
    {
        if (!Moves) return;
        var compositor = Compositor;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.Target = "Translation";
        move.SetVector3Parameter("By", new Vector3(x, y, 0));
        move.InsertExpressionKeyFrame(0, "this.StartingValue + By");
        move.InsertKeyFrame(1, Rest(element), Ease(compositor));
        move.Duration = Time(milliseconds);
        element.StartAnimation(move);
    }

    /// <summary>
    /// Slide: an element that is its own layer (the selected pill of a tab row, the sidebar) goes
    /// to `x` from where it is; its width is set at once by the caller, never animated.
    /// </summary>
    public static void Slide(UIElement element, float x, int milliseconds = 180, Action? completed = null, float y = 0, float? z = null)
    {
        var to = new Vector3(x, y, z ?? element.Translation.Z);
        if (!Enabled)
        {
            element.Translation = to;
            completed?.Invoke();
            return;
        }
        var batch = completed is null ? null : Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Move(element, to, milliseconds);
        if (batch is null) return;
        batch.Completed += (_, _) => completed!();
        batch.End();
    }

    /// <summary>
    /// Tick: a status ring turns to done over `host` (16 px or `size`): the disc grows from its
    /// middle in 160 ms, then the tick is drawn in 140 ms. The drawing stays until the host is
    /// drawn again; with animations off nothing is added, and the host's own Done ring shows.
    /// </summary>
    public static void Tick(FrameworkElement host, Windows.UI.Color disc, Windows.UI.Color tick, double size = 16)
    {
        if (!Moves) return;
        var compositor = Compositor;
        var scale = (float)(size / 16);
        var visual = compositor.CreateShapeVisual();
        visual.Size = new Vector2((float)size, (float)size);

        var circle = compositor.CreateEllipseGeometry();
        circle.Radius = new Vector2(6.2f * scale, 6.2f * scale);
        var fill = compositor.CreateSpriteShape(circle);
        fill.FillBrush = compositor.CreateColorBrush(disc);
        fill.Offset = new Vector2(8 * scale, 8 * scale);
        visual.Shapes.Add(fill);
        var grow = compositor.CreateVector2KeyFrameAnimation();
        grow.InsertKeyFrame(0, Vector2.Zero);
        grow.InsertKeyFrame(1, Vector2.One, Ease(compositor));
        grow.Duration = Time(160);
        fill.StartAnimation("Scale", grow);

        // The tick is two strokes, each drawn by its TrimEnd: 140 ms for both, after the disc.
        void Stroke(Vector2 from, Vector2 to, int after, int milliseconds)
        {
            var line = compositor.CreateLineGeometry();
            line.Start = from * scale;
            line.End = to * scale;
            line.TrimEnd = 0;
            var shape = compositor.CreateSpriteShape(line);
            shape.StrokeBrush = compositor.CreateColorBrush(tick);
            shape.StrokeThickness = 1.6f;
            shape.StrokeStartCap = CompositionStrokeCap.Round;
            shape.StrokeEndCap = CompositionStrokeCap.Round;
            visual.Shapes.Add(shape);
            var draw = compositor.CreateScalarKeyFrameAnimation();
            draw.InsertKeyFrame(0, 0);
            draw.InsertKeyFrame(1, 1, compositor.CreateLinearEasingFunction());
            draw.Duration = Time(milliseconds);
            draw.DelayTime = TimeSpan.FromMilliseconds(after);
            draw.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            line.StartAnimation("TrimEnd", draw);
        }
        Stroke(new Vector2(5.4f, 8.3f), new Vector2(7.2f, 10.1f), 160, 50);
        Stroke(new Vector2(7.2f, 10.1f), new Vector2(10.7f, 6.3f), 210, 90);
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(host, visual);
    }

    /// <summary>
    /// Live: the dot of an agent at work breathes, 1 to 0.35 and back in 1.8 s, opacity only, until
    /// <see cref="StopLive"/> or it leaves the tree. One timer moves every dot, ten steps a second:
    /// an endless animation has the compositor draw 60 frames a second for as long as an agent
    /// works, which measured 13 percent of a processor core. While the window is minimised it
    /// stands still (<see cref="Pause"/>).
    /// </summary>
    public static void Live(FrameworkElement element)
    {
        if (!Enabled) return;
        LiveDots.RemoveAll(entry => !entry.TryGetTarget(out var known) || ReferenceEquals(known, element));
        LiveDots.Add(new WeakReference<UIElement>(element));
        element.Unloaded -= OnLiveUnloaded;
        element.Unloaded += OnLiveUnloaded;
        Beat();
    }

    public static void StopLive(UIElement element)
    {
        LiveDots.RemoveAll(entry => !entry.TryGetTarget(out var known) || ReferenceEquals(known, element));
        element.Opacity = 1;
    }

    private static void OnLiveUnloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.Unloaded -= OnLiveUnloaded;
        StopLive(element);
    }

    private static DispatcherTimer? beat;

    /// Starts the timer; it stops by itself when no dot is left, the window is minimised, or animations are off.
    private static void Beat()
    {
        if (beat is null)
        {
            beat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            beat.Tick += (_, _) =>
            {
                LiveDots.RemoveAll(entry => !entry.TryGetTarget(out _));
                if (LiveDots.Count == 0 || paused || !Enabled) beat.Stop();
                var opacity = beat.IsEnabled ? 0.675 + 0.325 * Math.Cos(Environment.TickCount64 % 1800 / 1800.0 * 2 * Math.PI) : 1;
                foreach (var entry in LiveDots) if (entry.TryGetTarget(out var dot)) dot.Opacity = opacity;
            };
        }
        if (!paused && LiveDots.Count > 0) beat.Start();
    }

    /// The window was minimised (`true`) or came back: nothing repeats while nobody can see it.
    public static void Pause(bool minimised)
    {
        if (paused == minimised) return;
        paused = minimised;
        if (paused) beat?.Stop();
        else Beat();
    }

    public static double EaseOut(double progress) => 1 - Math.Pow(1 - progress, 3);

    public static double SpringValue(double seconds, double response = 0.32, double damping = 0.84)
    {
        if (seconds <= 0) return 0;
        var omega = 2 * Math.PI / Math.Max(0.05, response);
        var zeta = Math.Clamp(damping, 0.2, 1.0);
        if (zeta >= 0.999)
        {
            return 1 - Math.Exp(-omega * seconds) * (1 + omega * seconds);
        }
        var wd = omega * Math.Sqrt(1 - zeta * zeta);
        var decay = Math.Exp(-zeta * omega * seconds);
        return 1 - decay * (Math.Cos(wd * seconds) + (zeta / Math.Sqrt(1 - zeta * zeta)) * Math.Sin(wd * seconds));
    }

    /// A button under a press: down to 0.97 around its middle, or back, in 120 ms from wherever it is.
    public static void Press(FrameworkElement element, bool down)
    {
        if (!Enabled)
        {
            element.Scale = Vector3.One;
            return;
        }
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        element.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var press = compositor.CreateVector3KeyFrameAnimation();
        press.Target = "Scale";
        press.InsertKeyFrame(1, down ? new Vector3(0.97f, 0.97f, 1) : Vector3.One, Ease(compositor));
        press.Duration = Time(120);
        element.StartAnimation(press);
    }

    public static void Reveal(UIElement element, float x = 0, float y = 8, int milliseconds = 120)
    {
        if (!Enabled) return;
        Fade(element, (float)element.Opacity, milliseconds, 0);
        Move(element, Rest(element), milliseconds, Rest(element) + new Vector3(x, y, 0));
    }

    /// PopIn for the search bar, with its scrim: the panel grows from 0.97 and drops 4 px into place, 140 ms.
    public static void OverlayIn(FrameworkElement panel, UIElement scrim)
    {
        panel.Opacity = 1;
        panel.Scale = Vector3.One;
        panel.Translation = Rest(panel);
        scrim.Opacity = 1;
        if (!Enabled) return;
        Fade(scrim, 1, 140, 0);
        PopIn(panel);
    }

    /// The search bar closes, 105 ms; `completed` runs when it is gone, or at once with animations off.
    public static void OverlayOut(FrameworkElement panel, UIElement scrim, Action completed)
    {
        if (!Enabled)
        {
            completed();
            return;
        }
        var batch = Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Fade(scrim, 0, 105);
        Fade(panel, 0, 105);
        Size(panel, 0.985f, 105);
        Move(panel, Rest(panel) + new Vector3(0, -4, 0), 105);
        batch.Completed += (_, _) => completed();
        batch.End();
    }

    /// A progress line's fill, drawn at full width, goes to a share of it from the left edge, 240 ms.
    public static void Grow(FrameworkElement fill, double from, double to)
    {
        fill.CenterPoint = Vector3.Zero;
        fill.Scale = new Vector3((float)to, 1, 1);
        if (!Moves || Math.Abs(from - to) < 0.001) return;
        var compositor = Compositor;
        var grow = compositor.CreateVector3KeyFrameAnimation();
        grow.Target = "Scale";
        grow.InsertKeyFrame(0, new Vector3((float)from, 1, 1));
        grow.InsertKeyFrame(1, new Vector3((float)to, 1, 1), Ease(compositor));
        grow.Duration = Time(240);
        fill.StartAnimation(grow);
    }

    /// An element whose width was just set at once: it is seen going there from `from` times that width, about its middle, 240 ms.
    public static void Stretch(FrameworkElement element, double from)
    {
        if (!Moves || Math.Abs(from - 1) < 0.001) return;
        var compositor = Compositor;
        element.CenterPoint = new Vector3((float)element.Width / 2, 0, 0);
        var stretch = compositor.CreateVector3KeyFrameAnimation();
        stretch.Target = "Scale";
        stretch.InsertKeyFrame(0, new Vector3((float)from, 1, 1));
        stretch.InsertKeyFrame(1, Vector3.One, Ease(compositor));
        stretch.Duration = Time(240);
        element.StartAnimation(stretch);
    }

    /// A chart's bar comes up from its base line, once, 240 ms.
    public static void Rise(FrameworkElement bar)
    {
        if (!Moves) return;
        var compositor = Compositor;
        bar.CenterPoint = new Vector3(0, (float)bar.Height, 0);
        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.Target = "Scale";
        rise.InsertKeyFrame(0, new Vector3(1, 0, 1));
        rise.InsertKeyFrame(1, Vector3.One, Ease(compositor));
        rise.Duration = Time(240);
        bar.StartAnimation(rise);
    }

    /// The element starts `x`, `y` off its place and comes to rest, 160 ms.
    public static void Nudge(UIElement element, float x = 0, float y = 0)
    {
        if (!Enabled) return;
        Move(element, Rest(element), 160, Rest(element) + new Vector3(x, y, 0));
    }

    /// A card under the pointer: up by 2 px, or back down, 160 ms.
    public static void Raise(UIElement element, bool up)
    {
        if (Enabled) Move(element, new Vector3(0, up ? -2 : 0, element.Translation.Z), 160);
        else element.Translation = Rest(element);
    }

    /// An element that is on its way out fades where it is, 120 ms.
    public static void FadeOut(UIElement element)
    {
        if (Enabled) Fade(element, 0, 120);
    }

    /// The element fades to `opacity` from what it has now, or from `from`, which it keeps through a `delay`.
    public static void FadeTo(UIElement element, float opacity, int milliseconds, float? from = null, int delay = 0)
    {
        if (!Enabled)
        {
            element.Opacity = opacity;
            return;
        }
        var fade = Compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        if (from is { } start && !ByKeys) fade.InsertKeyFrame(0, start);
        fade.InsertKeyFrame(1, opacity, Ease(Compositor));
        fade.Duration = Time(milliseconds);
        if (delay > 0 && !ByKeys)
        {
            fade.DelayTime = TimeSpan.FromMilliseconds(delay);
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        }
        element.StartAnimation(fade);
    }

    /// The element grows or shrinks to `size` from the size it has now, 140 ms.
    public static void Scale(FrameworkElement element, float size, int milliseconds = 140)
    {
        if (Enabled)
        {
            Size(element, size, milliseconds);
            return;
        }
        var width = double.IsNaN(element.Width) ? element.ActualWidth : element.Width;
        var height = double.IsNaN(element.Height) ? element.ActualHeight : element.Height;
        element.CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0);
        element.Scale = new Vector3(size, size, 1);
    }
}

/// Reversible, velocity-preserving spring driver tied to display refresh; detaches cleanly on settle (zero idle CPU).
internal sealed class SpringAnimation
{
    private SpringState state;
    private SpringParameters parameters = SpringParameters.Panel;
    private EventHandler<object>? rendering;
    private Action<double>? onUpdate;
    private Action? onCompleted;
    private long lastTick;

    public SpringAnimation(double initialValue = 0) => state = new SpringState(initialValue);

    public bool IsRunning => rendering is not null;
    public double Value => state.Position;
    public double Velocity => state.Velocity;
    public double Target => state.Target;

    public void Snap(double value)
    {
        Stop();
        state.Snap(value);
    }

    public void AnimateTo(
        double target,
        SpringParameters spring,
        Action<double> update,
        Action? completed = null,
        double? initialVelocity = null)
    {
        parameters = spring;
        onUpdate = update;
        onCompleted = completed;

        if (!Motion.Moves)
        {
            Stop();
            state.Snap(target);
            update(target);
            completed?.Invoke();
            return;
        }

        state.SetTarget(target, initialVelocity);
        if (state.IsSettled(parameters))
        {
            Stop();
            state.Snap(target);
            update(target);
            completed?.Invoke();
            return;
        }

        if (rendering is not null) return;

        lastTick = Stopwatch.GetTimestamp();
        rendering = OnRendering;
        CompositionTarget.Rendering += rendering;
    }

    private void OnRendering(object? sender, object e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = (now - lastTick) / (double)Stopwatch.Frequency;
        lastTick = now;

        var settled = state.Step(dt, parameters);
        var update = onUpdate;
        var done = onCompleted;
        if (settled) Stop();
        update?.Invoke(state.Position);
        if (settled) done?.Invoke();
    }

    public void Stop()
    {
        if (rendering is not null)
        {
            CompositionTarget.Rendering -= rendering;
            rendering = null;
        }
        onUpdate = null;
        onCompleted = null;
    }
}

internal sealed class FrameAnimation
{
    private EventHandler<object>? rendering;

    public bool IsRunning => rendering is not null;

    public void Start(int milliseconds, Action<double> update, Action? completed = null)
    {
        Stop();
        if (!Motion.Moves)
        {
            update(1);
            completed?.Invoke();
            return;
        }

        var clock = Stopwatch.StartNew();
        rendering = (_, _) =>
        {
            var progress = Math.Min(1, clock.Elapsed.TotalMilliseconds / milliseconds);
            update(Motion.EaseOut(progress));
            if (progress < 1) return;
            Stop();
            completed?.Invoke();
        };
        CompositionTarget.Rendering += rendering;
    }

    public void StartSpring(Action<double> update, Action? completed = null, double response = 0.32, double damping = 0.84)
    {
        Stop();
        if (!Motion.Moves)
        {
            update(1);
            completed?.Invoke();
            return;
        }

        var settleSeconds = Math.Max(0.28, response * 1.35);
        var clock = Stopwatch.StartNew();
        rendering = (_, _) =>
        {
            var elapsed = clock.Elapsed.TotalSeconds;
            if (elapsed >= settleSeconds)
            {
                update(1);
                Stop();
                completed?.Invoke();
                return;
            }
            update(Motion.SpringValue(elapsed, response, damping));
        };
        CompositionTarget.Rendering += rendering;
    }

    public void Stop()
    {
        if (rendering is null) return;
        CompositionTarget.Rendering -= rendering;
        rendering = null;
    }
}
