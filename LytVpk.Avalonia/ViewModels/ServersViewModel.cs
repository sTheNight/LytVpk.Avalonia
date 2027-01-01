using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Net.Sockets;
using System.Text.Json;

namespace LytVpk.Avalonia.ViewModels;

internal sealed record ServerRow(SavedServer Server, ServerOnline? Info = null, string? Error = null) {
    public string Name => Server.Name;
    public string Address => Server.Address;
    public string Map => Info?.Map ?? "—";
    public string Status => Error is not null ? "查询失败" : Info?.PlayerCount ?? "待查询";
    public bool IsOnline => Info is not null && Error is null;
    public bool HasError => Error is not null;
    public string Hint => Error ?? Info?.Name ?? Address;
}

internal sealed partial class ServersViewModel : ObservableObject {
    private const string RefreshKey = "servers-refresh";
    private const string PlayersKey = "servers-players";

    private static readonly IReadOnlyList<SelectOption> SortList = [
        new("权重排序", "weight"),
        new("在线人数", "players"),
        new("名称排序", "name")
    ];

    private readonly WorkspaceViewModel _workspace;
    public IReadOnlyList<SelectOption> SortOptions => SortList;
    [ObservableProperty] public partial SelectOption? SelectedSort { get; set; } = SortList[0];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty))]
    public partial IReadOnlyList<ServerRow> Servers { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRecent))]
    public partial IReadOnlyList<RecentlyConnected> Recent { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ServerRow? Selected { get; set; }
    public bool Empty => Servers.Count == 0;
    public bool HasRecent => Recent.Count > 0;
    public bool HasSelection => Selected is not null;

    internal ServersViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
        Update();
    }

    partial void OnSelectedSortChanged(SelectOption? value) {
        if (Servers.Count <= 1)
            return;
        var selected = Selected?.Address;
        Servers = ApplySort(Servers);
        Selected = Servers.FirstOrDefault(row => row.Address == selected);
    }

    private ServerRow[] ApplySort(IEnumerable<ServerRow> rows) {
        var mode = SelectedSort?.Value ?? "weight";
        return mode switch {
            "players" => rows
                .OrderByDescending(r => r.IsOnline)
                .ThenByDescending(r => r.Info?.Players ?? -1)
                .ThenByDescending(r => r.Server.Weight)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            "name" => rows
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            _ => rows
                .OrderByDescending(r => r.Server.Weight)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray()
        };
    }

    private void Update() {
        var selected = Selected?.Address;
        var previous = Servers.GroupBy(row => row.Address, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var rows = (_workspace.State.ServerData.Servers ?? []).Where(item => !string.IsNullOrWhiteSpace(item.Address))
            .Select(item => previous.GetValueOrDefault(item.Address) is { } row ? row with { Server = item } : new ServerRow(item));
        Servers = ApplySort(rows);
        Selected = Servers.FirstOrDefault(row => row.Address == selected);
        Recent = _workspace.State.ServerData.RecentServers ?? [];
    }

    internal static (List<SavedServer> Added, int Skipped, List<string> Errors) ParseBatchServers(
        string input, IReadOnlyList<SavedServer> existing) {
        var added = new List<SavedServer>();
        var errors = new List<string>();
        var skipped = 0;

        var seenAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in existing) {
            if (!string.IsNullOrWhiteSpace(item.Address)) {
                try { seenAddresses.Add(ServerAddress.Parse(item.Address).Value); } catch (FormatException) { }
            }
            if (!string.IsNullOrWhiteSpace(item.Name))
                usedNames.Add(item.Name.Trim());
        }

        var nextNumber = 1;
        string NextAutoName() {
            while (usedNames.Contains($"服务器{nextNumber}"))
                nextNumber++;
            var candidate = $"服务器{nextNumber++}";
            usedNames.Add(candidate);
            return candidate;
        }

        var lines = input.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
        for (var i = 0; i < lines.Length; i++) {
            var line = lines[i].Trim();
            if (line.Length == 0)
                continue;

            var commaIndex = line.IndexOfAny([',', '，']);
            var addressText = commaIndex >= 0 ? line[..commaIndex].Trim() : line;
            var nameText = commaIndex >= 0 ? line[(commaIndex + 1)..].Trim() : "";

            string canonical;
            try {
                canonical = ServerAddress.Parse(addressText).Value;
            } catch (FormatException exception) {
                errors.Add($"第 {i + 1} 行：{exception.Message}");
                continue;
            }

            if (!seenAddresses.Add(canonical)) {
                skipped++;
                continue;
            }

            var name = string.IsNullOrEmpty(nameText) ? NextAutoName() : nameText;
            usedNames.Add(name);
            added.Add(new(name, canonical, 0));
        }

        return (added, skipped, errors);
    }

    internal Task AddProtocolAsync(string name, string address) =>
        _workspace.RunActionAsync(async () => {
            var canonical = ServerAddress.Parse(address).Value;
            if ((_workspace.State.ServerData.Servers ?? []).Any(item => SameAddress(item.Address, canonical))) {
                _workspace.SetStatus("该服务器已收藏。");
                return;
            }
            if (await _workspace.Desktop.ConfirmAsync("收藏服务器", $"{name}\n{canonical}", "收藏"))
                Save(new(name, canonical, 0), null);
        });

    [RelayCommand] private Task AddAsync() => EditAsync(null);
    [RelayCommand] private Task EditSelectedAsync() => Selected is { } row ? EditAsync(row.Server) : Task.CompletedTask;

    [RelayCommand]
    private async Task BatchAddAsync() {
        var draft = "";
        while (true) {
            var input = await _workspace.Desktop.EditAsync(
                "批量添加服务器",
                "每行一个地址，名称可选（逗号分隔）",
                draft,
                "添加",
                multiline: true);
            if (input is null) {
                _workspace.SetStatus("已取消批量添加。");
                return;
            }

            draft = input;
            var existing = _workspace.State.ServerData.Servers ?? [];
            var (added, skipped, errors) = ParseBatchServers(input, existing);
            if (errors.Count > 0) {
                await _workspace.Desktop.ShowAsync("格式有误", string.Join('\n', errors));
                continue;
            }

            if (added.Count == 0) {
                _workspace.SetStatus(skipped > 0 ? $"跳过 {skipped} 个重复地址。" : "未输入服务器地址。");
                return;
            }

            var servers = existing.ToList();
            servers.AddRange(added);
            _workspace.State.SaveServers(_workspace.State.ServerData with { Servers = servers });
            Update();
            _workspace.SetStatus(skipped > 0
                ? $"已添加 {added.Count} 个服务器，跳过 {skipped} 个重复。"
                : $"已添加 {added.Count} 个服务器。");
            return;
        }
    }

    private Task EditAsync(SavedServer? item) => _workspace.RunActionAsync(async () => {
        if (await _workspace.Desktop.EditServerAsync(item, direct: false) is { } result)
            Save(result, item);
        else
            _workspace.SetStatus("已取消编辑。");
    });

    private void Save(ServerInput input, SavedServer? existing) {
        var address = ServerAddress.Parse(input.Address).Value;
        var name = string.IsNullOrWhiteSpace(input.Name) ? address : input.Name.Trim();
        var servers = (_workspace.State.ServerData.Servers ?? []).Where(item => item != existing).ToList();
        if (servers.Any(item => SameAddress(item.Address, address)))
            throw new InvalidOperationException($"已收藏服务器 {address}。");
        servers.Add(new(name, address, input.Weight));
        _workspace.State.SaveServers(_workspace.State.ServerData with { Servers = servers });
        Update();
        Selected = Servers.FirstOrDefault(row => row.Address == address);
        _workspace.SetStatus($"已保存 {name}。");
    }

    [RelayCommand]
    private Task RemoveAsync() => Selected is not { } row ? Task.CompletedTask
        : _workspace.RunActionAsync(async () => {
            if (!await _workspace.Desktop.ConfirmAsync("移除服务器", $"从收藏中移除「{row.Name}」？", "移除")) {
                _workspace.SetStatus("已取消移除。");
                return;
            }
            var servers = (_workspace.State.ServerData.Servers ?? []).Where(item => item != row.Server).ToList();
            _workspace.State.SaveServers(_workspace.State.ServerData with { Servers = servers });
            Update();
            _workspace.SetStatus("已移除服务器。");
        });

    [RelayCommand]
    private Task RefreshAsync() => _workspace.RunTaskAsync(
        new TaskOptions(TaskKind.Servers, "正在查询服务器…", Key: RefreshKey,
            Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: false),
        async token => {
            var servers = Servers.ToArray();
            using var limit = new SemaphoreSlim(6);
            var refreshed = await Task.WhenAll(servers.Select(async row => {
                await limit.WaitAsync(token);
                try {
                    var info = await SourceServer.InfoAsync(ServerAddress.Parse(row.Address), token);
                    return row with { Info = info, Error = null };
                } catch (Exception exception) when (exception is SocketException or TimeoutException or IOException or
                                                     InvalidDataException or FormatException) {
                    return row with { Info = null, Error = exception.Message };
                } finally { limit.Release(); }
            }));
            token.ThrowIfCancellationRequested();
            var oldSelection = Selected?.Address;
            Servers = ApplySort(refreshed);
            Selected = Servers.FirstOrDefault(row => row.Address == oldSelection);
            _workspace.SetStatus($"查询完成 · {refreshed.Count(row => row.Info is not null)} / {refreshed.Length} 台服务器响应。");
        });

    [RelayCommand]
    private async Task PlayersAsync() {
        if (Selected is not { } row)
            return;

        string? summary = null;
        var status = await _workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Servers, "正在查询玩家…", Key: PlayersKey,
                Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false),
            async token => {
                var address = ServerAddress.Parse(row.Address);
                var info = await SourceServer.InfoAsync(address, token);
                var players = await SourceServer.PlayersAsync(address, token);
                summary = $"{info.Name}\n{info.Map} · {info.Mode} · {info.PlayerCount}\n\n" +
                    (players.Length == 0 ? "服务器未返回玩家。" : string.Join('\n', players.Select(player => $"{player.Name}  ·  {player.Summary}")));
                _workspace.SetStatus($"已读取 {players.Length} 位玩家。");
            });

        if (status == TaskRunStatus.Completed && summary is not null)
            await _workspace.Desktop.ShowAsync("服务器详情", summary);
    }

    [RelayCommand]
    private Task ConnectAsync() => Selected is { } row ? ConnectToAsync(row.Name, row.Address) : Task.CompletedTask;

    [RelayCommand]
    private Task ConnectRecentAsync(RecentlyConnected? item) => item is not null
        ? ConnectToAsync(item.Name, item.Address) : Task.CompletedTask;

    [RelayCommand]
    private Task DirectAsync() => _workspace.RunActionAsync(async () => {
        if (await _workspace.Desktop.EditServerAsync(null, direct: true) is { } target)
            await ConnectAsync(target.Name, target.Address);
        else
            _workspace.SetStatus("已取消连接。");
    });

    private Task ConnectToAsync(string name, string address) => _workspace.RunActionAsync(() => ConnectAsync(name, address));

    private async Task ConnectAsync(string name, string address) {
        var normalized = ServerAddress.Parse(address).Value;
        await _workspace.Desktop.OpenExternalAsync($"steam://connect/{normalized}");
        var recent = (_workspace.State.ServerData.RecentServers ?? []).Where(item => item.Address != normalized)
            .Prepend(new RecentlyConnected(string.IsNullOrWhiteSpace(name) ? normalized : name, normalized,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            .Take(12).ToList();
        _workspace.State.SaveServers(_workspace.State.ServerData with { RecentServers = recent });
        Update();
        _workspace.SetStatus($"已向 Steam 发送连接请求 · {normalized}");
    }

    [RelayCommand]
    private Task ExportAsync() => _workspace.RunActionAsync(async () => {
        var list = _workspace.State.ServerData.Servers ?? [];
        if (await _workspace.Desktop.SaveAsync("导出服务器收藏", "LytVPK-servers.json", "json") is { } file) {
            Files.AtomicWrite(file, path => File.WriteAllText(path, JsonSerializer.Serialize(list, AppJsonContext.Default.ListSavedServer)), overwrite: true);
            _workspace.SetStatus($"已导出 {list.Count} 个服务器。");
        } else
            _workspace.SetStatus("已取消导出。");
    });

    [RelayCommand]
    private Task CopyAsync() => _workspace.RunActionAsync(async () => {
        var servers = _workspace.State.ServerData.Servers ?? [];
        await _workspace.Desktop.WriteClipboardAsync(JsonSerializer.Serialize(servers, AppJsonContext.Default.ListSavedServer));
        _workspace.SetStatus("已复制服务器收藏。");
        _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已复制服务器收藏", $"共 {servers.Count:N0} 个服务器。");
    }, errorNotificationTitle: "复制服务器收藏失败");

    [RelayCommand]
    private Task ImportAsync() => _workspace.RunActionAsync(async () => {
        var files = await _workspace.Desktop.OpenAsync("导入服务器收藏", ["*.json"]);
        if (files is [var file])
            ImportJson(await File.ReadAllTextAsync(file));
        else
            _workspace.SetStatus("已取消导入。");
    });

    [RelayCommand]
    private Task PasteAsync() => _workspace.RunActionAsync(async () => {
        var json = await _workspace.Desktop.ReadClipboardAsync();
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("剪贴板中没有服务器 JSON。");
        ImportJson(json);
    });

    private void ImportJson(string text) {
        using var json = JsonDocument.Parse(text);
        var items = json.RootElement.ValueKind switch {
            JsonValueKind.Array => json.RootElement.Deserialize(AppJsonContext.Default.ListSavedServer),
            JsonValueKind.Object => json.RootElement.Deserialize(AppJsonContext.Default.ServerStorage)?.Servers,
            _ => null
        } ?? throw new InvalidDataException("无法读取服务器列表。");
        var merged = (_workspace.State.ServerData.Servers ?? []).ToList();
        var added = 0;
        var skipped = 0;
        foreach (var item in items) {
            if (item is null || string.IsNullOrWhiteSpace(item.Address)) {
                skipped++;
                continue;
            }
            try {
                var address = ServerAddress.Parse(item.Address).Value;
                if (merged.Any(existing => SameAddress(existing.Address, address))) {
                    skipped++;
                    continue;
                }
                merged.Add(new(string.IsNullOrWhiteSpace(item.Name) ? address : item.Name, address, item.Weight));
                added++;
            } catch (FormatException) { skipped++; }
        }
        _workspace.State.SaveServers(_workspace.State.ServerData with { Servers = merged });
        Update();
        _workspace.SetStatus($"已导入 {added} 个服务器 · 跳过 {skipped} 项。");
    }

    private static bool SameAddress(string address, string canonical) {
        try { return ServerAddress.Parse(address).Value == canonical; } catch (FormatException) { return false; }
    }
}
