using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Lucide.Avalonia;

namespace LytVpk.Avalonia.Controls;

public sealed partial class PageHeader : ContentControl {
    [GeneratedStyledProperty] public partial string? Title { get; set; }
}

public sealed partial class OptionRow : ContentControl {
    [GeneratedStyledProperty] public partial LucideIconKind Icon { get; set; }
    [GeneratedStyledProperty] public partial string? Title { get; set; }
    [GeneratedStyledProperty] public partial string? Description { get; set; }
}

public sealed partial class EmptyState : TemplatedControl {
    [GeneratedStyledProperty] public partial LucideIconKind Icon { get; set; }
    [GeneratedStyledProperty] public partial string? Title { get; set; }
    [GeneratedStyledProperty] public partial string? Description { get; set; }
}
