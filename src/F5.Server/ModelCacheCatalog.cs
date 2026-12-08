using System.Security.Cryptography;
internal sealed record ModelCachePart(string Name,string Sha256);
internal sealed record ModelCacheFile(string Name,string Sha256,long? Bytes,string State);
internal sealed record ModelCacheReport(string Club,DateTimeOffset At,ModelCacheFile[] Files);
internal static class ModelCacheCatalog {
    internal const long MaxPart=5L*1024*1024*1024;
    internal static readonly ModelCachePart[] Parts=[
        new("qwen2.5-7b-instruct-q4_k_m-00001-of-00002.gguf","dfce12e3862a5283ccfb88221b48480e58745165de856439950d0f22590580db"),
        new("qwen2.5-7b-instruct-q4_k_m-00002-of-00002.gguf","539cf93f78e887edea1c04e2d7d8cdaca9d01dae9c9025bcb8accbe29df3d72a")
    ];
    internal static async Task<bool> Verify(Stream f,ModelCachePart part,CancellationToken ct){
        if(!f.CanSeek||f.Length<=4||f.Length>MaxPart)return false;
        f.Position=0;var header=new byte[4];await f.ReadExactlyAsync(header,ct);if(!header.AsSpan().SequenceEqual("GGUF"u8))return false;
        f.Position=0;return Convert.ToHexString(await SHA256.HashDataAsync(f,ct)).Equals(part.Sha256,StringComparison.OrdinalIgnoreCase);
    }
    internal static async Task SelfTest(){
        var bytes="GGUFfixture"u8.ToArray();var hash=Convert.ToHexString(SHA256.HashData(bytes));var part=new ModelCachePart("fixture.gguf",hash);
        using var data=new MemoryStream(bytes);if(!await Verify(data,part,CancellationToken.None)||await Verify(data,part with{Sha256=Parts[0].Sha256},CancellationToken.None)||Parts.Length!=2||Parts.Any(x=>x.Sha256.Length!=64||!x.Sha256.All(Uri.IsHexDigit)))throw new Exception("Model cache hash verification failed");
        Console.WriteLine("PASS: fixed GGUF catalog and streamed SHA-256 validation");
    }
}
