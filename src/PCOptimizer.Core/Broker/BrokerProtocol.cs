using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Core.Broker;

/// <summary>
/// The only things the elevated broker will do. There are no free-form arguments (paths,
/// process names, command lines). Operations that act on one item take an opaque
/// <see cref="BrokerRequest.TargetId"/> that the broker itself issued and resolves again.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<BrokerOperation>))]
public enum BrokerOperation
{
    Ping,
    Shutdown,
    FlushDns,
    CleanWindowsTemp,
    CreateRestorePoint,
    ListJournal,
    UndoJournalEntry,
    SetStartupItemState,
    ReadBootPerformance,
    MeasureSystemTargets,
    CleanWindowsUpdateCache,
    CleanDeliveryOptimisation,
    CleanSystemErrorReports,
    RemoveWindowsOld,
    ComponentStoreCleanup,
    ReadMachineHealth,
}

public sealed record BrokerRequest(BrokerOperation Operation, string? TargetId = null, bool Enable = false, int Version = BrokerProtocol.Version);

public sealed record SizeEntry(string Id, string Name, long Bytes, bool Exists);

public sealed record BrokerResponse(bool Ok, string Message, long BytesFreed = 0)
{
    public List<JournalEntry>? Journal { get; init; }
    public List<BootRecord>? Boots { get; init; }
    public List<BootDegradation>? Degradations { get; init; }
    public List<SizeEntry>? Sizes { get; init; }
    public MachineHealth? Health { get; init; }
}

/// <summary>Line-delimited JSON framing with hard size limits.</summary>
public static class BrokerProtocol
{
    public const int Version = 2;

    /// <summary>Requests are tiny; anything bigger is rejected.</summary>
    public const int MaxMessageBytes = 4096;

    /// <summary>Responses can carry lists (journal, boot history).</summary>
    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>Pipe name is per user SID so two users on one PC never share a broker.</summary>
    public static string PipeName(string userSid) => $"PCOptimizer.Broker.{userSid}";

    public static byte[] Encode(BrokerRequest request) =>
        Frame(JsonSerializer.SerializeToUtf8Bytes(request, CoreJsonContext.Default.BrokerRequest), MaxMessageBytes);

    public static byte[] Encode(BrokerResponse response) =>
        Frame(JsonSerializer.SerializeToUtf8Bytes(response, CoreJsonContext.Default.BrokerResponse), MaxResponseBytes);

    /// <returns>The request, or null if malformed, of another version, or carrying an invalid target ID.</returns>
    public static BrokerRequest? DecodeRequest(ReadOnlySpan<byte> line)
    {
        try
        {
            var req = JsonSerializer.Deserialize(line, CoreJsonContext.Default.BrokerRequest);
            if (req is null || req.Version != Version || !Enum.IsDefined(req.Operation)) return null;
            if (req.TargetId is not null && !IsValidTargetId(req.TargetId)) return null;
            return req;
        }
        catch (JsonException) { return null; }
    }

    public static BrokerResponse? DecodeResponse(ReadOnlySpan<byte> line)
    {
        try { return JsonSerializer.Deserialize(line, CoreJsonContext.Default.BrokerResponse); }
        catch (JsonException) { return null; }
    }

    /// <summary>IDs are lowercase/uppercase hex or letters/digits only, at most 64 characters.</summary>
    public static bool IsValidTargetId(string id) =>
        id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>Reads one newline-terminated message; returns null on EOF or if it exceeds <paramref name="maxBytes"/>.</summary>
    public static async Task<byte[]?> ReadMessageAsync(Stream stream, CancellationToken ct, int maxBytes = MaxMessageBytes)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Min(maxBytes, 64 * 1024));
        var chunk = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) return null;
            int newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            int take = newline >= 0 ? newline : read;
            if (buffer.WrittenCount + take > maxBytes) return null;
            buffer.Write(chunk.AsSpan(0, take));
            // One message per connection in each direction, so anything after the newline is ignored.
            if (newline >= 0) return buffer.WrittenSpan.ToArray();
        }
    }

    private static byte[] Frame(byte[] json, int max)
    {
        if (json.Length + 1 > max) throw new InvalidOperationException("Message too large.");
        var framed = new byte[json.Length + 1];
        json.CopyTo(framed, 0);
        framed[^1] = (byte)'\n';
        return framed;
    }
}
