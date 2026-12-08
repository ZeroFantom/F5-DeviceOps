using System.Buffers.Binary;
using System.Text.Json;
namespace F5.Shared;
// One local request per pipe connection; bounded frames, no arbitrary network destinations.
public record LocalAgentRequest(string Id,string Token,string Method,string Path,string? Body);
public record LocalAgentReply(int Status,string? Body);
public static class LocalTransport {
    public const string PipeName="F5.DeviceOps.Agent.v1";
    const int MaxFrame=2*1024*1024;
    public static bool Valid(LocalAgentRequest r)=>Guid.TryParseExact(r.Id,"N",out _)&&r.Token is {Length:64}&&r.Token.All(Uri.IsHexDigit)&&(r.Method switch {
        "GET"=>(r.Path is "software" or "guest-knowledge" or "desktop/work" or "guest-ticket" or "game-rooms" or "game-rooms/invitations" or "guest-scenario-library" or "guest-graph-library")&&r.Body==null,
        "WAIT"=>r.Path=="wake"&&long.TryParse(r.Body,out _),
        "POST"=>r.Body!=null&&r.Body.Length<=512*1024&&(r.Path is "heartbeat" or "events" or "process-view" or "guest-notice/ack" or "guest-ticket" or "guest-ideas" or "guest-bonus-estimate" or "game-rooms/open" or "game-rooms/extend" or "game-rooms/close" or "game-rooms/invite" or "game-rooms/join" or "game-rooms/attendance" or "ai-download/claim" or "ai-download/finish" or "admin-pin/verify" or "admin-pin/software" or "desktop/result" or "transfer/list" or "transfer/offer" or "transfer/accept" or "transfer/cancel" or "transfer/upload" or "transfer/read" or "transfer/receipt" || ResultPath(r.Path)|| InvitationPath(r.Path)),
        _=>false});
    static bool InvitationPath(string path){var parts=path.Split('/');return parts.Length==3&&parts[0]=="game-rooms"&&parts[1]=="invitations"&&Guid.TryParseExact(parts[2],"N",out _);}
    static bool ResultPath(string path){var parts=path.Split('/');return parts.Length==3&&parts[0]=="jobs"&&Guid.TryParseExact(parts[1],"N",out _)&&parts[2]=="result";}
    public static async Task Write<T>(Stream stream,T value,CancellationToken ct){var bytes=JsonSerializer.SerializeToUtf8Bytes(value);if(bytes.Length>MaxFrame)throw new InvalidDataException("Local IPC frame too large");var size=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);await stream.WriteAsync(size,ct);await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);}
    public static async Task<T> Read<T>(Stream stream,CancellationToken ct){var size=new byte[4];await stream.ReadExactlyAsync(size,ct);var n=BinaryPrimitives.ReadInt32LittleEndian(size);if(n<=0||n>MaxFrame)throw new InvalidDataException("Invalid local IPC frame");var bytes=new byte[n];await stream.ReadExactlyAsync(bytes,ct);return JsonSerializer.Deserialize<T>(bytes)??throw new InvalidDataException("Invalid local IPC message");}
}

public record LocalJobRequest(string Kind);
