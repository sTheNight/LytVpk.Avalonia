using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;
using LytVpk.Avalonia.Views;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace LytVpk.Avalonia.Tests;

public class FeatureTests {
    private sealed class FakeDesktopDialogs : IDesktopDialogs {
        public Task<string?> FolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string[]> OpenAsync(string title, string[] patterns, bool multiple = false) => Task.FromResult(Array.Empty<string>());
        public Task<string?> SaveAsync(string title, string name, string extension) => Task.FromResult<string?>(null);
        public Task ShowAsync(string title, string message) => Task.CompletedTask;
        public Task ShowModDetailsAsync(ModDetailsViewModel details) => Task.CompletedTask;
        public Task ShowConflictsAsync(ConflictResultsViewModel conflicts) => Task.CompletedTask;
        public Task ShowProblemModScanAsync(ProblemModScanViewModel scanner) => Task.CompletedTask;
        public Task ShowModUpdatesAsync(ModUpdatesViewModel updates) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string action) => Task.FromResult(true);
        public Task<string?> EditAsync(string title, string label, string value, string action, bool multiline = false) => Task.FromResult<string?>(null);
        public Task<ServerInput?> EditServerAsync(SavedServer? existing, bool direct) => Task.FromResult<ServerInput?>(null);
        public Task<string?> ReadClipboardAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardAsync(string text) => Task.CompletedTask;
        public void ShowNotification(DesktopNotificationType type, string title, string message) { }
        public Task OpenExternalAsync(string target) => Task.CompletedTask;
    }

    private static byte[] CreateMinimalVpk() {
        var bytes = new byte[13];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0x55AA1234);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), 1);
        bytes[12] = 0;
        return bytes;
    }

    private static byte[] CreateZipBytes(bool empty) {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) {
            if (!empty) {
                var entry = zip.CreateEntry("test.txt");
                using var stream = entry.Open();
                stream.Write("hello"u8);
            }
        }
        return ms.ToArray();
    }

    private static ModItem MakeMod(string path, ModLocation location = ModLocation.Addons,
        string? workshopId = null, DateTimeOffset? installedUpdatedAt = null, DateTime? modified = null) =>
        new(path, location, Path.GetFileNameWithoutExtension(path), "其他", [], 100,
            modified ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            null, null, workshopId, null, 1, installedUpdatedAt);

    [Fact]
    public void VpkArchiveDetectsRenamedZipAndHandlesCorruptFiles() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-archive-probe");
        try {
            var validVpk = Path.Combine(dir.FullName, "valid.vpk");
            File.WriteAllBytes(validVpk, CreateMinimalVpk());
            Assert.Empty(VpkArchive.Open(validVpk).Entries);

            var zipBytes = CreateZipBytes(empty: false);
            var fakeZip = Path.Combine(dir.FullName, "fake.vpk");
            File.WriteAllBytes(fakeZip, zipBytes);
            var zipEx = Assert.Throws<InvalidDataException>(() => VpkArchive.Open(fakeZip));
            Assert.Contains("ZIP", zipEx.Message);

            var emptyZip = Path.Combine(dir.FullName, "empty-zip.vpk");
            File.WriteAllBytes(emptyZip, CreateZipBytes(empty: true));
            var emptyZipEx = Assert.Throws<InvalidDataException>(() => VpkArchive.Open(emptyZip));
            Assert.Contains("ZIP", emptyZipEx.Message);

            var truncatedZip = Path.Combine(dir.FullName, "truncated-zip.vpk");
            File.WriteAllBytes(truncatedZip, zipBytes[..^22]);
            Assert.Null(VpkArchive.DetectRenamedArchiveFormat(truncatedZip));
            var truncEx = Assert.Throws<InvalidDataException>(() => VpkArchive.Open(truncatedZip));
            Assert.DoesNotContain("ZIP", truncEx.Message);

            var random = Path.Combine(dir.FullName, "random.vpk");
            File.WriteAllBytes(random, "not a valid vpk file"u8.ToArray());
            Assert.Null(VpkArchive.DetectRenamedArchiveFormat(random));

            var tooShort = Path.Combine(dir.FullName, "short.vpk");
            File.WriteAllBytes(tooShort, CreateMinimalVpk()[..8]);
            Assert.Throws<InvalidDataException>(() => VpkArchive.Open(tooShort));
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProblemModScannerBisectsWithoutAndWithFixedMods() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-problem-scan");
        try {
            var addons = Path.Combine(dir.FullName, "addons");
            var disabled = Path.Combine(addons, "disabled");
            Directory.CreateDirectory(disabled);

            var names = new[] { "a.vpk", "b.vpk", "c.vpk", "d.vpk" };
            var mods = names.Select(n => {
                var p = Path.Combine(addons, n);
                File.WriteAllBytes(p, CreateMinimalVpk());
                return MakeMod(p);
            }).ToArray();
            var previouslyDisabled = Path.Combine(disabled, "old.vpk");
            File.WriteAllBytes(previouslyDisabled, CreateMinimalVpk());

            // 1. Without fixed mods: locate b.vpk
            var session = ProblemModScanner.Start(addons, mods, []);
            Assert.Equal(ProblemScanPhase.Group, session.Phase);
            Assert.Equal(["a.vpk", "b.vpk"], session.CurrentEnabled);
            session = ProblemModScanner.SubmitResult(session, problemStillExists: true);
            Assert.Equal(["a.vpk"], session.CurrentEnabled);
            session = ProblemModScanner.SubmitResult(session, problemStillExists: false);
            Assert.Equal(["b.vpk"], session.CurrentEnabled);
            session = ProblemModScanner.SubmitResult(session, problemStillExists: true);
            Assert.False(session.Active);
            Assert.Equal(ProblemScanStatus.Found, session.Status);
            Assert.Equal("b.vpk", session.SuspectMod);
            Assert.All(names, n => Assert.True(File.Exists(Path.Combine(addons, n))));
            Assert.True(File.Exists(previouslyDisabled));

            // 2. Fixed baseline problem stops cleanly
            var fixedFail = ProblemModScanner.Start(addons, mods, ["a.vpk"]);
            Assert.Equal(ProblemScanPhase.FixedBaseline, fixedFail.Phase);
            fixedFail = ProblemModScanner.SubmitResult(fixedFail, problemStillExists: true);
            Assert.False(fixedFail.Active);
            Assert.Equal(ProblemScanStatus.FixedProblem, fixedFail.Status);
            Assert.All(names, n => Assert.True(File.Exists(Path.Combine(addons, n))));

            // 3. ConflictWithFixed detection via CandidateAlone
            var conflict = ProblemModScanner.Start(addons, mods, ["a.vpk", "d.vpk"]);
            conflict = ProblemModScanner.SubmitResult(conflict, problemStillExists: false); // baseline OK
            conflict = ProblemModScanner.SubmitResult(conflict, problemStillExists: true);  // b triggers with fixed
            Assert.Equal(ProblemScanPhase.CandidateAlone, conflict.Phase);
            Assert.Equal(["b.vpk"], conflict.CurrentEnabled);
            Assert.False(File.Exists(Path.Combine(addons, "a.vpk")));
            conflict = ProblemModScanner.SubmitResult(conflict, problemStillExists: false); // alone OK => conflict
            Assert.Equal(ProblemScanStatus.ConflictWithFixed, conflict.Status);
            Assert.Equal("b.vpk", conflict.SuspectMod);
            Assert.All(names, n => Assert.True(File.Exists(Path.Combine(addons, n))));

            // 4. Reject stale fixed selection
            Assert.Throws<InvalidOperationException>(() => ProblemModScanner.Start(addons, mods, ["missing.vpk"]));

            // 5. All fixed + gone => Inconclusive
            var allFixed = ProblemModScanner.Start(addons, mods, names);
            allFixed = ProblemModScanner.SubmitResult(allFixed, problemStillExists: false);
            Assert.Equal(ProblemScanStatus.Inconclusive, allFixed.Status);

            // 6. Restore leaves previously disabled untouched
            var active = ProblemModScanner.Start(addons, mods, ["a.vpk"]);
            var restored = ProblemModScanner.Restore(active);
            Assert.Equal(ProblemScanStatus.Restored, restored.Status);
            Assert.All(names, n => Assert.True(File.Exists(Path.Combine(addons, n))));
            Assert.True(File.Exists(previouslyDisabled));
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ModMetadataAndThumbnailsRespectManualFlagsAndCleanupSidecars() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-meta-edit");
        try {
            var vpk = Path.Combine(dir.FullName, "sample.vpk");
            File.WriteAllBytes(vpk, CreateMinimalVpk());
            var meta = Path.ChangeExtension(vpk, ".meta");
            File.WriteAllText(meta, """{"custom_field": 42, "title": "Old"}""");

            var mod = ModLibrary.Inspect(vpk, ModLocation.Addons, useWorkshopMetadata: true);
            ModLibrary.SaveMetadata(mod, new ModMetadataEdit("手动标题", "手动作者", "手动简介", "https://steamcommunity.com/sharedfiles/filedetails/?id=123456"));

            // Unknown JSON fields preserved
            var savedJson = File.ReadAllText(meta);
            Assert.Contains("\"custom_field\": 42", savedJson);

            // Manual fields remain visible even when automatic workshop metadata is disabled
            var inspectedOff = ModLibrary.Inspect(vpk, ModLocation.Addons, useWorkshopMetadata: false);
            Assert.Equal("手动标题", inspectedOff.Title);
            Assert.Equal("手动作者", inspectedOff.Author);
            Assert.Equal("手动简介", inspectedOff.Description);
            Assert.Equal("123456", inspectedOff.WorkshopId);

            // Replacing sidecar thumbnail removes old extension
            var jpgPath = ModLibrary.SaveThumbnailBytes(vpk, [0xFF, 0xD8, 0xFF, 0xE0], ".jpg");
            Assert.True(File.Exists(jpgPath));
            var pngPath = ModLibrary.SaveThumbnailBytes(vpk, [0x89, 0x50, 0x4E, 0x47], ".png");
            Assert.True(File.Exists(pngPath));
            Assert.False(File.Exists(jpgPath));
            Assert.Equal(pngPath, ModLibrary.FindSidecarThumbnail(vpk));

            ModLibrary.RemoveThumbnail(vpk);
            Assert.Null(ModLibrary.FindSidecarThumbnail(vpk));
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ModUpdateServiceDetectsUpdatesIgnoresSkewAndReportsUnavailable() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-update-check");
        var previousFetcher = ModUpdateService.FetchHandler;
        try {
            var baseTime = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
            var modNew = MakeMod(Path.Combine(dir.FullName, "111.vpk"), workshopId: "111", installedUpdatedAt: baseTime);
            var modSkew = MakeMod(Path.Combine(dir.FullName, "222.vpk"), workshopId: "222", installedUpdatedAt: baseTime);
            var modMissing = MakeMod(Path.Combine(dir.FullName, "444.vpk"), workshopId: "444", installedUpdatedAt: baseTime);
            File.WriteAllText(Path.ChangeExtension(modMissing.Path, ".meta"), "{}");

            var newerTime = baseTime.AddHours(2);
            ModUpdateService.FetchHandler = (_, _, _) => Task.FromResult(new Dictionary<string, WorkshopItem> {
                ["111"] = new() { Id = "111", Result = 1, Title = "New", TimeUpdated = newerTime.ToUnixTimeSeconds(), FileUrl = "https://cdn.example/111.vpk" },
                ["222"] = new() { Id = "222", Result = 1, Title = "Skew", TimeUpdated = baseTime.AddSeconds(30).ToUnixTimeSeconds(), FileUrl = "https://cdn.example/222.vpk" },
                ["444"] = new() { Id = "444", Result = 9, Title = "Gone" }
            });

            var report = await ModUpdateService.CheckUpdatesAsync("primary", [modNew, modSkew, modMissing], TestContext.Current.CancellationToken);
            Assert.Equal(3, report.CheckedCount);
            Assert.Single(report.Updates);
            Assert.Equal("111", report.Updates[0].Mod.WorkshopId);
            Assert.Single(report.Unavailable);
            Assert.Equal("444", report.Unavailable[0].Mod.WorkshopId);
        } finally {
            ModUpdateService.FetchHandler = previousFetcher;
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueueEnforcesConcurrencyRetryAndCoverFallback() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-dl-features");
        try {
            var addons = Path.Combine(dir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(dir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons, MaxConcurrentDownloads = 2, WorkshopMetaEnabled = true });
            var workspace = new WorkspaceViewModel(state, new FakeDesktopDialogs());

            var currentRunning = 0;
            var maxObserved = 0;
            var attempts = new Dictionary<string, int>();
            var startOrder = new List<string>();
            var releaseFirstTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            workspace.Downloads.DownloadHandler = async (_, item, _, overwritePath, _, token) => {
                int now;
                lock (startOrder) {
                    startOrder.Add(item.Id);
                    attempts[item.Id] = attempts.GetValueOrDefault(item.Id) + 1;
                    now = ++currentRunning;
                    maxObserved = Math.Max(maxObserved, now);
                    if (now == 2)
                        bothStarted.TrySetResult();
                }
                try {
                    if (item.Id is "1" or "2")
                        await releaseFirstTwo.Task.WaitAsync(token);
                    if (item.Id == "3" && attempts["3"] == 1)
                        throw new HttpRequestException("临时网络故障");

                    var target = overwritePath ?? Path.Combine(addons, $"{item.Id}.vpk");
                    File.WriteAllBytes(target, CreateMinimalVpk());
                    return target;
                } finally {
                    lock (startOrder)
                        currentRunning--;
                }
            };

            workspace.Downloads.CoverDownloadHandler = (_, _, _) =>
                throw new HttpRequestException("封面超时");

            await workspace.Downloads.EnqueueConfirmedAsync(addons, [
                new WorkshopItem { Id = "1", Title = "One", CoverUrl = "https://cdn.example/1.jpg" },
                new WorkshopItem { Id = "2", Title = "Two" },
                new WorkshopItem { Id = "3", Title = "Three" },
                new WorkshopItem { Id = "4", Title = "Four" }
            ], writeMetadata: true);

            await bothStarted.Task;
            releaseFirstTwo.SetResult();
            if (workspace.Downloads.ActiveDrainTask is { } drain1)
                await drain1;

            Assert.Equal(2, maxObserved);
            Assert.Equal(["1", "2"], startOrder.Take(2));

            // Completed items leave ActiveTasks and go into History; failed #3 stays retryable in ActiveTasks
            Assert.Single(workspace.Downloads.ActiveTasks);
            var task3 = workspace.Downloads.ActiveTasks[0];
            Assert.Equal("3", task3.Item.Id);
            Assert.Equal(DownloadTaskState.Failed, task3.State);
            Assert.True(workspace.Downloads.HasFailedTasks);

            // Retry failed #3
            workspace.Downloads.RetryTaskCommand.Execute(task3);
            if (workspace.Downloads.ActiveDrainTask is { } drain2)
                await drain2;

            Assert.Empty(workspace.Downloads.ActiveTasks);
            Assert.False(workspace.Downloads.HasFailedTasks);
            Assert.Equal(4, workspace.Downloads.History.Count(r => r.IsCompleted));

            // In-place update uses overwriteTargetPath
            string? capturedOverwrite = null;
            workspace.Downloads.DownloadHandler = (_, item, _, overwritePath, _, _) => {
                capturedOverwrite = overwritePath;
                return Task.FromResult(overwritePath!);
            };
            var existingPath = Path.Combine(addons, "1.vpk");
            var mod = MakeMod(existingPath, workshopId: "1");
            var added = await workspace.Downloads.EnqueueModUpdatesAsync([
                new ModUpdateEntry(mod, new WorkshopItem { Id = "1", Title = "One v2", FileUrl = "https://cdn.example/1-v2.vpk" },
                    DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, false)
            ]);
            Assert.Equal(1, added);
            if (workspace.Downloads.ActiveDrainTask is { } drain3)
                await drain3;
            Assert.Equal(existingPath, capturedOverwrite);
        } finally {
            dir.Delete(recursive: true);
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public async Task WorkshopDownloadResumesWithRange206AndFallsBackOn200() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-resume-test");
        try {
            var fullVpk = CreateMinimalVpk();
            var item = new WorkshopItem { Id = "9001", Title = "Resume Test", FileUrl = "https://cdn.example/9001.vpk" };
            var partPath = WorkshopService.GetPartialPath(dir.FullName, item);
            var etagPath = partPath + ".etag";

            // Seed a partial download (first 6 bytes) and ETag validator
            File.WriteAllBytes(partPath, fullVpk[..6]);
            File.WriteAllText(etagPath, "\"v1\"");

            RangeHeaderValue? capturedRange = null;
            string? capturedIfRange = null;
            using var client206 = new HttpClient(new StubHttpHandler(req => {
                capturedRange = req.Headers.Range;
                capturedIfRange = req.Headers.IfRange?.EntityTag?.Tag;
                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) {
                    Content = new ByteArrayContent(fullVpk[6..])
                };
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(6, fullVpk.Length - 1, fullVpk.Length);
                resp.Content.Headers.ContentLength = fullVpk.Length - 6;
                resp.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return resp;
            }));

            var progress = new Progress<TransferProgress>();
            var saved = await WorkshopService.DownloadAsync(client206, dir.FullName, item, false, progress, TestContext.Current.CancellationToken);
            Assert.NotNull(capturedRange);
            Assert.Equal(6, capturedRange!.Ranges.Single().From);
            Assert.Equal("\"v1\"", capturedIfRange);
            Assert.Equal(fullVpk, File.ReadAllBytes(saved));
            Assert.False(File.Exists(partPath));
            Assert.False(File.Exists(etagPath));

            // 200 OK fallback restarts from byte 0 without duplicating bytes
            var item2 = new WorkshopItem { Id = "9002", Title = "Fallback Test", FileUrl = "https://cdn.example/9002.vpk" };
            var part2 = WorkshopService.GetPartialPath(dir.FullName, item2);
            File.WriteAllBytes(part2, fullVpk[..5]);

            using var client200 = new HttpClient(new StubHttpHandler(_ => {
                var resp = new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new ByteArrayContent(fullVpk)
                };
                resp.Content.Headers.ContentLength = fullVpk.Length;
                return resp;
            }));

            var saved2 = await WorkshopService.DownloadAsync(client200, dir.FullName, item2, false, progress, TestContext.Current.CancellationToken);
            Assert.Equal(fullVpk, File.ReadAllBytes(saved2));
            Assert.False(File.Exists(part2));
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueuePauseAndResumeCompletesItemCleanly() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-pause-resume");
        try {
            var addons = Path.Combine(dir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(dir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons, WorkshopMetaEnabled = false });
            var workspace = new WorkspaceViewModel(state, new FakeDesktopDialogs());

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempt = 0;
            workspace.Downloads.DownloadHandler = async (_, item, _, _, _, token) => {
                if (Interlocked.Increment(ref attempt) == 1) {
                    started.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
                var path = Path.Combine(addons, $"{item.Id}.vpk");
                File.WriteAllBytes(path, CreateMinimalVpk());
                return path;
            };

            await workspace.Downloads.EnqueueConfirmedAsync(addons, [
                new WorkshopItem { Id = "7001", Title = "Pausable" }
            ], writeMetadata: false);

            await started.Task;
            var task = workspace.Downloads.ActiveTasks.Single();
            task.Transfer = new TransferProgress(50, 100, "Pausable");
            Assert.True(task.ShowProgress);

            workspace.Downloads.PauseTaskCommand.Execute(task);
            if (workspace.Downloads.ActiveDrainTask is { } drain1)
                await drain1;

            Assert.Single(workspace.Downloads.ActiveTasks);
            Assert.Equal(DownloadTaskState.Paused, task.State);
            Assert.True(task.ShowProgress);
            Assert.Equal(50, task.Percent);
            Assert.True(workspace.Downloads.HasPausedTasks);
            Assert.Empty(workspace.Downloads.History);

            workspace.Downloads.ResumeTaskCommand.Execute(task);
            if (workspace.Downloads.ActiveDrainTask is { } drain2)
                await drain2;

            Assert.Empty(workspace.Downloads.ActiveTasks);
            Assert.False(workspace.Downloads.HasPausedTasks);
            Assert.Single(workspace.Downloads.History);
            Assert.True(workspace.Downloads.History[0].IsCompleted);
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EnqueuingSecondTaskWhileFirstDownloadsStartsImmediately() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-parallel-dispatch");
        try {
            var addons = Path.Combine(dir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(dir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons, MaxConcurrentDownloads = 3, WorkshopMetaEnabled = false });
            var workspace = new WorkspaceViewModel(state, new FakeDesktopDialogs());

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseBoth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            workspace.Downloads.DownloadHandler = async (_, item, _, _, _, token) => {
                if (item.Id == "8001")
                    firstStarted.TrySetResult();
                if (item.Id == "8002")
                    secondStarted.TrySetResult();
                await releaseBoth.Task.WaitAsync(token);
                var path = Path.Combine(addons, $"{item.Id}.vpk");
                File.WriteAllBytes(path, CreateMinimalVpk());
                return path;
            };

            await workspace.Downloads.EnqueueConfirmedAsync(addons, [new WorkshopItem { Id = "8001", Title = "First" }], false);
            await firstStarted.Task;

            // Add a second task while the first is still blocked downloading
            await workspace.Downloads.EnqueueConfirmedAsync(addons, [new WorkshopItem { Id = "8002", Title = "Second" }], false);

            // Second task must start immediately without waiting for the first
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            Assert.All(workspace.Downloads.ActiveTasks, t => Assert.Equal(DownloadTaskState.Downloading, t.State));

            releaseBoth.SetResult();
            if (workspace.Downloads.ActiveDrainTask is { } drain)
                await drain;

            Assert.Empty(workspace.Downloads.ActiveTasks);
            Assert.Equal(2, workspace.Downloads.History.Count(r => r.IsCompleted));
        } finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ServersBatchParseAndSortingBehaveAsExpected() {
        var existing = new List<SavedServer> {
            new("服务器1", "10.0.0.1:27015", 5),
            new("Alpha", "10.0.0.2:27015", 0)
        };

        var (added, skipped, errors) = ServersViewModel.ParseBatchServers("""
            192.0.2.10:27017,北港合作服
            example.net
            [2001:db8::1]:27016，测试服

            10.0.0.1:27015,重复已有
            example.net:27015,本批重复
            """, existing);

        Assert.Empty(errors);
        Assert.Equal(2, skipped);
        Assert.Equal(3, added.Count);
        Assert.Equal(("北港合作服", "192.0.2.10:27017", 0), (added[0].Name, added[0].Address, added[0].Weight));
        Assert.Equal(("服务器2", "example.net:27015", 0), (added[1].Name, added[1].Address, added[1].Weight));
        Assert.Equal(("测试服", "[2001:db8::1]:27016", 0), (added[2].Name, added[2].Address, added[2].Weight));

        // Any invalid line produces line-numbered error
        var (_, _, badErrors) = ServersViewModel.ParseBatchServers("ok.example.com\n\nbad address here", existing);
        Assert.Single(badErrors);
        Assert.StartsWith("第 3 行：", badErrors[0]);
    }

    [AvaloniaFact]
    public void ServersPageSupportsSortingAndF5Shortcut() {
        var dir = Directory.CreateTempSubdirectory("lytvpk-servers-ui");
        try {
            var state = new StateStore(dir.FullName);
            state.SaveServers(new([
                new("Zeta", "127.0.0.1:27015", 1),
                new("Alpha", "127.0.0.2:27015", 10)
            ], []));
            var workspace = new WorkspaceViewModel(state, new FakeDesktopDialogs());
            var page = new ServersPage { DataContext = workspace.Servers };
            var window = new Window { Content = page, Width = 700, Height = 560 };
            try {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                // Default weight sort: Alpha (10) before Zeta (1)
                Assert.Equal(["Alpha", "Zeta"], workspace.Servers.Servers.Select(s => s.Name));

                // Name sort
                workspace.Servers.SelectedSort = workspace.Servers.SortOptions.Single(o => o.Value == "name");
                Assert.Equal(["Alpha", "Zeta"], workspace.Servers.Servers.Select(s => s.Name));

                // F5 triggers refresh
                window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                // Refresh completes or starts cleanly without throwing
                Assert.Equal(2, workspace.Servers.Servers.Count);
            } finally {
                window.Close();
            }
        } finally {
            dir.Delete(recursive: true);
        }
    }
}
