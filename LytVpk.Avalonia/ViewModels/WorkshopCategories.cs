using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed record WorkshopTagOption(string Label, string? Tag, string? BadgeLabel = null);
internal sealed record WorkshopCategoryGroup(string Label, IReadOnlyList<WorkshopTagOption> Items);

internal static class WorkshopCategories {
    public static IReadOnlyList<WorkshopCategoryGroup> Groups { get; } = [
        new("全部分类", []),
        new("幸存者", [
            new("全部", "Survivors", "幸存者"),
            new("Bill", "Bill"),
            new("Francis", "Francis"),
            new("Louis", "Louis"),
            new("Zoey", "Zoey"),
            new("Coach", "Coach"),
            new("Ellis", "Ellis"),
            new("Nick", "Nick"),
            new("Rochelle", "Rochelle")
        ]),
        new("感染者", [
            new("全部", "Infected", "感染者"),
            new("特感", "Special Infected", "特殊感染者"),
            new("Tank", "Tank"),
            new("Witch", "Witch"),
            new("Hunter", "Hunter"),
            new("Smoker", "Smoker"),
            new("Boomer", "Boomer"),
            new("Charger", "Charger"),
            new("Jockey", "Jockey"),
            new("Spitter", "Spitter"),
            new("普通感染者", "Common Infected")
        ]),
        new("模式 & 战役", [
            new("战役", "Campaigns"),
            new("合作", "Co-op"),
            new("生存", "Survival"),
            new("对抗", "Versus"),
            new("清道夫", "Scavenge"),
            new("写实", "Realism"),
            new("写实对抗", "Realism Versus"),
            new("突变", "Mutations", "突变模式"),
            new("单人", "Single Player")
        ]),
        new("武器", [
            new("全部", "Weapons", "武器"),
            new("步枪", "Rifle"),
            new("冲锋枪", "SMG"),
            new("散弹枪", "Shotgun"),
            new("狙击枪", "Sniper"),
            new("手枪", "Pistol"),
            new("近战", "Melee"),
            new("榴弹", "Grenade Launcher"),
            new("M60", "M60"),
            new("投掷物", "Throwable")
        ]),
        new("物品", [
            new("全部", "Items", "道具"),
            new("治疗包", "Medkit"),
            new("电击器", "Defibrillator"),
            new("肾上腺素", "Adrenaline"),
            new("止痛药", "Pills")
        ]),
        new("其他资源", [
            new("UI", "UI", "界面"),
            new("音效", "Sounds"),
            new("脚本", "Scripts"),
            new("模型", "Models"),
            new("纹理", "Textures", "贴图"),
            new("杂项", "Miscellaneous", "其他"),
            new("其他", "Other")
        ])
    ];

    private static readonly Dictionary<string, string> BadgeLabels = BuildBadgeLabels();

    private static Dictionary<string, string> BuildBadgeLabels() {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in Groups) {
            foreach (var item in group.Items) {
                if (item.Tag is not null)
                    map[item.Tag] = item.BadgeLabel ?? item.Label;
            }
        }
        return map;
    }

    public static string[] FromTags(WorkshopTag[]? tags) {
        if (tags is not { Length: > 0 })
            return [];

        var names = tags.Select(t => t.Tag).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        var categories = names
            .Select(tag => BadgeLabels.GetValueOrDefault(tag))
            .OfType<string>()
            .Distinct()
            .OrderBy(name => name switch {
                "战役" => -1,
                "其他" => 2,
                "模型" or "贴图" or "音效" => 1,
                _ => 0
            })
            .ToArray();
        return categories.Length > 0 ? categories : names;
    }
}
