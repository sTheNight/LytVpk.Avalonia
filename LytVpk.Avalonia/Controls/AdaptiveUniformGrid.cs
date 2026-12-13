using Avalonia;
using Avalonia.Controls.Primitives;

namespace LytVpk.Avalonia.Controls;

public sealed partial class AdaptiveUniformGrid : UniformGrid {
    static AdaptiveUniformGrid() => AffectsMeasure<AdaptiveUniformGrid>(MinItemWidthProperty);

    [GeneratedStyledProperty(DefaultValue = 216d, ValidateMethodName = nameof(IsValidWidth))]
    public partial double MinItemWidth { get; set; }

    private static bool IsValidWidth(double width) => double.IsFinite(width) && width > 0;

    protected override Size MeasureOverride(Size availableSize) {
        if (double.IsFinite(availableSize.Width)) {
            var columns = Math.Max(1, (int)((availableSize.Width + ColumnSpacing) / (MinItemWidth + ColumnSpacing)));
            if (Columns != columns)
                Columns = columns;
        }

        return base.MeasureOverride(availableSize);
    }
}
