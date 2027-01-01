using System.Text.Json;
using System.Text.Json.Serialization;

namespace LytVpk.Avalonia.Services;

internal sealed record MicrosoftTranslateTextItem(string Text);
internal sealed record OpenAiChatMessage(string Role, string Content);
internal sealed record OpenAiChatRequest(string Model, OpenAiChatMessage[] Messages, double Temperature);

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ServerStorage))]
[JsonSerializable(typeof(List<SavedServer>))]
[JsonSerializable(typeof(WatchStorage))]
[JsonSerializable(typeof(List<DownloadRecord>))]
[JsonSerializable(typeof(DownloadRecord[]))]
[JsonSerializable(typeof(ProblemScanSession))]
[JsonSerializable(typeof(CdnIpOption[]))]
[JsonSerializable(typeof(WorkshopService.Envelope))]
[JsonSerializable(typeof(WorkshopService.MiniProfileResponse))]
[JsonSerializable(typeof(WorkshopItem[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(MicrosoftTranslateTextItem[]))]
[JsonSerializable(typeof(OpenAiChatRequest))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
