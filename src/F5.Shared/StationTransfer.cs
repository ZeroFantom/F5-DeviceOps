namespace F5.Shared;
public record TransferPeer(string Id,string Name);
public record TransferOfferRequest(string Session,string TargetId,string Name,long Size,string Sha256);
public record TransferAction(string Session,string Id);
public record TransferChunkRequest(string Session,string Id,long Offset,byte[] Data);
public record TransferReadRequest(string Session,string Id,long Offset);
public record TransferReceipt(string Session,string Id,string Sha256);
public record TransferView(string Id,string SourceId,string SourceName,string TargetId,string TargetName,string Name,long Size,string Sha256,string State,long Uploaded,DateTimeOffset ExpiresAt);
public record TransferList(TransferPeer[] Peers,TransferView[] Transfers);
public record TransferChunk(long Offset,byte[] Data);
public static class TransferPolicy {
    public const int ChunkBytes=128*1024,MaxBytes=16*1024*1024;
    public static bool Hash(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    public static bool Id(string? s)=>Guid.TryParseExact(s,"N",out _);
    public static bool Name(string? s){
        if(s is not {Length:>=1 and <=180}||s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')||s.Any(ch=>char.IsControl(ch)||ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'))return false;
        var stem=s.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&!(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&"123456789¹²³".Contains(stem[3]));
    }
}
