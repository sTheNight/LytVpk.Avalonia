using Avalonia;
using Avalonia.Controls.Primitives;

namespace LytVpk.Avalonia.Controls;

public sealed class AdaptiveUniformGrid : UniformGrid {
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<AdaptiveUniformGrid, double>(nameof(MinItemWidth), 216,
            validate: width => double.IsFinite(width) && width > 0);

    static AdaptiveUniformGrid() => AffectsMeasure<AdaptiveUniformGrid>(MinItemWidthProperty);

    public double MinItemWidth {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) {
        if (double.IsFinite(availableSize.Width)) {
            var columns = Math.Max(1, (int)((availableSize.Width + ColumnSpacing) / (MinItemWidth + ColumnSpacing)));
            if (Columns != columns)
                Columns = columns;
        }

        return base.MeasureOverride(availableSize);
    }
}
