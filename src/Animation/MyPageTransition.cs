using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaAnimation = Avalonia.Animation.Animation;

namespace LytVpk.Avalonia.Animation;

public sealed class MyPageTransition : IPageTransition
{
    // Forward page navigation values from WinUI's EntranceNavigationTransitionInfo.
    private const double EnterOffset = 140;

    private readonly AvaloniaAnimation _fadeOut = new()
    {
        Duration = TimeSpan.FromMilliseconds(150),
        Easing = new SplineEasing(0.7, 0, 1, 0.5),
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0),
                Setters = { new Setter { Property = Visual.OpacityProperty, Value = 1d } }
            },
            new KeyFrame
            {
                Cue = new Cue(1),
                Setters = { new Setter { Property = Visual.OpacityProperty, Value = 0d } }
            }
        }
    };

    public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(300);

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        var pendingReveal = to?.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Template);
        TranslateTransform? translation = null;
        try
        {
            using (to?.SetValue(InputElement.IsHitTestVisibleProperty, false, BindingPriority.Animation))
            {
                if (from is not null)
                {
                    using var outgoingInput = from.SetValue(InputElement.IsHitTestVisibleProperty, false, BindingPriority.Animation);
                    // Keep the outgoing page transparent between the last animation frame and hiding its presenter.
                    using var outgoingOpacity = from.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Template);
                    await _fadeOut.RunAsync(from, cancellationToken);
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    from.IsVisible = false;
                }
            }

            if (to is null || cancellationToken.IsCancellationRequested)
                return;

            to.IsVisible = true;
            // The resting position is also the animation's end position when the keyframes are removed.
            translation = new TranslateTransform();
            translation.PropertyChanged += OnEntranceOffsetApplied;
            using var entranceTransform = to.SetValue(Visual.RenderTransformProperty, translation, BindingPriority.Animation);
            await new AvaloniaAnimation
            {
                Duration = Duration,
                Easing = new SplineEasing(0.1, 0.9, 0.2, 1),
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0),
                        Setters = { new Setter { Property = TranslateTransform.YProperty, Value = EnterOffset } }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1),
                        Setters = { new Setter { Property = TranslateTransform.YProperty, Value = 0d } }
                    }
                }
            }.RunAsync(to, cancellationToken);
        }
        finally
        {
            if (translation is not null)
                translation.PropertyChanged -= OnEntranceOffsetApplied;

            pendingReveal?.Dispose();
        }

        void OnEntranceOffsetApplied(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (pendingReveal is null || args.Property != TranslateTransform.YProperty || args.GetNewValue<double>() <= 0)
                return;

            // Reveal at the first animated position so the page never flashes at its resting position.
            var reveal = pendingReveal;
            pendingReveal = null;
            reveal.Dispose();
        }
    }
}
