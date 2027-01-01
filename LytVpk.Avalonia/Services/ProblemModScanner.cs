using System.Text.Json.Serialization;

namespace LytVpk.Avalonia.Services;

internal enum ProblemScanPhase {
    None,
    FixedBaseline,
    Group,
    CandidateAlone
}

internal enum ProblemScanStatus {
    Idle,
    Running,
    Found,
    ConflictWithFixed,
    FixedProblem,
    Inconclusive,
    Restored
}

internal sealed record ProblemScanSession {
    public string Root { get; init; } = "";
    public bool Active { get; init; }
    public ProblemScanPhase Phase { get; init; } = ProblemScanPhase.None;
    public ProblemScanStatus Status { get; init; } = ProblemScanStatus.Idle;
    public int Step { get; init; }
    public string[] AllManaged { get; init; } = [];
    public string[] FixedMods { get; init; } = [];
    public string[] Candidates { get; init; } = [];
    public string[] CurrentTestGroup { get; init; } = [];
    public string[] CurrentEnabled { get; init; } = [];
    public string? SuspectMod { get; init; }
    public string Message { get; init; } = "";

    [JsonIgnore] public int TotalStepsEstimate => Candidates.Length <= 1 ? 1 : (int)Math.Ceiling(Math.Log2(Candidates.Length)) + (FixedMods.Length > 0 ? 1 : 0);
}

internal static class ProblemModScanner {
    public static ProblemScanSession Start(string root, IReadOnlyList<ModItem> availableMods, IReadOnlyList<string> fixedNames) {
        Files.CheckDirectory(root);
        var enabledLocals = availableMods
            .Where(item => item.Location == ModLocation.Addons && item.Warning is null)
            .Select(item => item.Name)
            .Distinct(Files.PathComparer)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        if (enabledLocals.Length < 2)
            throw new InvalidOperationException("至少需要 2 个已启用的本地 Mod 才能进行二分排查。");

        var localSet = enabledLocals.ToHashSet(Files.PathComparer);
        var fixedSet = new HashSet<string>(Files.PathComparer);
        foreach (var name in fixedNames) {
            if (!localSet.Contains(name))
                throw new InvalidOperationException($"固定启用的 Mod 不存在或未启用：{name}");
            fixedSet.Add(name);
        }

        var fixedList = enabledLocals.Where(fixedSet.Contains).ToArray();
        var candidates = enabledLocals.Where(name => !fixedSet.Contains(name)).ToArray();

        ProblemScanSession session;
        if (fixedList.Length > 0) {
            ApplyEnabledState(root, enabledLocals, fixedList);
            session = new ProblemScanSession {
                Root = root,
                Active = true,
                Phase = ProblemScanPhase.FixedBaseline,
                Status = ProblemScanStatus.Running,
                Step = 1,
                AllManaged = enabledLocals,
                FixedMods = fixedList,
                Candidates = candidates,
                CurrentTestGroup = [],
                CurrentEnabled = fixedList,
                Message = $"仅启用 {fixedList.Length} 个固定 Mod，请测试是否复现。"
            };
        } else {
            var half = SplitFirstHalf(candidates);
            ApplyEnabledState(root, enabledLocals, half);
            session = new ProblemScanSession {
                Root = root,
                Active = true,
                Phase = ProblemScanPhase.Group,
                Status = ProblemScanStatus.Running,
                Step = 1,
                AllManaged = enabledLocals,
                FixedMods = [],
                Candidates = candidates,
                CurrentTestGroup = half,
                CurrentEnabled = half,
                Message = $"启用 {half.Length} / {candidates.Length} 个候选 Mod。"
            };
        }

        return session;
    }

    public static ProblemScanSession SubmitResult(ProblemScanSession session, bool problemStillExists) {
        if (!session.Active)
            throw new InvalidOperationException("当前没有进行中的问题 Mod 排查。");

        var root = session.Root;
        Files.CheckDirectory(root);

        if (session.Phase == ProblemScanPhase.FixedBaseline) {
            if (problemStillExists) {
                RestoreAll(root, session.AllManaged);
                return session with {
                    Active = false,
                    Phase = ProblemScanPhase.None,
                    Status = ProblemScanStatus.FixedProblem,
                    CurrentEnabled = session.AllManaged,
                    SuspectMod = null,
                    Message = "问题出在固定 Mod 中，已恢复全部 Mod。"
                };
            }

            if (session.Candidates.Length == 0) {
                RestoreAll(root, session.AllManaged);
                return session with {
                    Active = false,
                    Phase = ProblemScanPhase.None,
                    Status = ProblemScanStatus.Inconclusive,
                    CurrentEnabled = session.AllManaged,
                    SuspectMod = null,
                    Message = "固定 Mod 正常且无其他候选，已恢复全部 Mod。"
                };
            }

            var group = session.Candidates.Length == 1 ? session.Candidates : SplitFirstHalf(session.Candidates);
            var enabled = session.FixedMods.Concat(group).ToArray();
            ApplyEnabledState(root, session.AllManaged, enabled);
            return session with {
                Phase = ProblemScanPhase.Group,
                Step = session.Step + 1,
                CurrentTestGroup = group,
                CurrentEnabled = enabled,
                Message = $"启用固定 Mod 与 {group.Length} / {session.Candidates.Length} 个候选 Mod。"
            };
        }

        if (session.Phase == ProblemScanPhase.Group) {
            var testedSet = session.CurrentTestGroup.ToHashSet(Files.PathComparer);
            var remaining = problemStillExists
                ? session.CurrentTestGroup
                : session.Candidates.Where(name => !testedSet.Contains(name)).ToArray();

            if (remaining.Length == 0) {
                RestoreAll(root, session.AllManaged);
                return session with {
                    Active = false,
                    Phase = ProblemScanPhase.None,
                    Status = ProblemScanStatus.Inconclusive,
                    CurrentEnabled = session.AllManaged,
                    SuspectMod = null,
                    Message = "未能复现问题，已恢复全部 Mod。"
                };
            }

            if (remaining.Length == 1) {
                var suspect = remaining[0];
                if (!problemStillExists) {
                    // Suspect was in the untested half: verify it actually triggers the issue first.
                    var verifyEnabled = session.FixedMods.Append(suspect).ToArray();
                    ApplyEnabledState(root, session.AllManaged, verifyEnabled);
                    return session with {
                        Phase = ProblemScanPhase.Group,
                        Step = session.Step + 1,
                        Candidates = remaining,
                        CurrentTestGroup = remaining,
                        CurrentEnabled = verifyEnabled,
                        Message = $"复核最后候选：{suspect}"
                    };
                }

                if (session.FixedMods.Length > 0) {
                    ApplyEnabledState(root, session.AllManaged, [suspect]);
                    return session with {
                        Phase = ProblemScanPhase.CandidateAlone,
                        Step = session.Step + 1,
                        Candidates = remaining,
                        CurrentTestGroup = remaining,
                        CurrentEnabled = [suspect],
                        SuspectMod = suspect,
                        Message = $"仅启用「{suspect}」，确认是否单独触发。"
                    };
                }

                RestoreAll(root, session.AllManaged);
                return session with {
                    Active = false,
                    Phase = ProblemScanPhase.None,
                    Status = ProblemScanStatus.Found,
                    Candidates = remaining,
                    CurrentEnabled = session.AllManaged,
                    SuspectMod = suspect,
                    Message = $"已定位：{suspect}，已恢复全部 Mod。"
                };
            }

            var nextGroup = SplitFirstHalf(remaining);
            var nextEnabled = session.FixedMods.Concat(nextGroup).ToArray();
            ApplyEnabledState(root, session.AllManaged, nextEnabled);
            return session with {
                Phase = ProblemScanPhase.Group,
                Step = session.Step + 1,
                Candidates = remaining,
                CurrentTestGroup = nextGroup,
                CurrentEnabled = nextEnabled,
                Message = $"剩余 {remaining.Length} 个候选，启用其中 {nextGroup.Length} 个。"
            };
        }

        if (session.Phase == ProblemScanPhase.CandidateAlone) {
            var suspect = session.SuspectMod ?? session.Candidates.FirstOrDefault();
            RestoreAll(root, session.AllManaged);
            if (problemStillExists) {
                return session with {
                    Active = false,
                    Phase = ProblemScanPhase.None,
                    Status = ProblemScanStatus.Found,
                    CurrentEnabled = session.AllManaged,
                    SuspectMod = suspect,
                    Message = $"已定位：{suspect}（单独触发），已恢复全部 Mod。"
                };
            }

            return session with {
                Active = false,
                Phase = ProblemScanPhase.None,
                Status = ProblemScanStatus.ConflictWithFixed,
                CurrentEnabled = session.AllManaged,
                SuspectMod = suspect,
                Message = $"已定位：{suspect} 与固定 Mod 冲突，已恢复全部 Mod。"
            };
        }

        throw new InvalidOperationException("排查会话状态无效。");
    }

    public static ProblemScanSession Restore(ProblemScanSession session) {
        if (!string.IsNullOrWhiteSpace(session.Root) && Directory.Exists(session.Root))
            RestoreAll(session.Root, session.AllManaged);
        return session with {
            Active = false,
            Phase = ProblemScanPhase.None,
            Status = ProblemScanStatus.Restored,
            CurrentEnabled = session.AllManaged,
            Message = "已取消并恢复全部 Mod。"
        };
    }

    private static string[] SplitFirstHalf(string[] candidates) {
        var count = Math.Max(1, candidates.Length / 2);
        return candidates[..count];
    }

    private static void ApplyEnabledState(string root, IReadOnlyList<string> allManaged, IReadOnlyList<string> shouldBeEnabled) {
        var enabledSet = shouldBeEnabled.ToHashSet(Files.PathComparer);
        var disabledDir = Path.Combine(root, "disabled");
        Directory.CreateDirectory(disabledDir);

        foreach (var name in allManaged) {
            var activePath = Path.Combine(root, name);
            var disabledPath = Path.Combine(disabledDir, name);
            var wantEnabled = enabledSet.Contains(name);

            if (wantEnabled && !File.Exists(activePath) && File.Exists(disabledPath)) {
                MoveByPath(root, disabledPath, ModLocation.Disabled, ModLocation.Addons);
            } else if (!wantEnabled && File.Exists(activePath) && !File.Exists(disabledPath)) {
                MoveByPath(root, activePath, ModLocation.Addons, ModLocation.Disabled);
            }
        }
    }

    private static void RestoreAll(string root, IReadOnlyList<string> allManaged) {
        var disabledDir = Path.Combine(root, "disabled");
        if (!Directory.Exists(disabledDir))
            return;
        foreach (var name in allManaged) {
            var activePath = Path.Combine(root, name);
            var disabledPath = Path.Combine(disabledDir, name);
            if (!File.Exists(activePath) && File.Exists(disabledPath))
                MoveByPath(root, disabledPath, ModLocation.Disabled, ModLocation.Addons);
        }
    }

    private static void MoveByPath(string root, string path, ModLocation from, ModLocation to) {
        var dummy = new ModItem(path, from, "", "", [], 0, DateTime.MinValue, null, null, null, null, 0);
        ModLibrary.ChangeState(root, dummy, to);
    }
}
