using System.Net;
using System.Security.Cryptography;
using F5.Shared;
namespace F5.AgentInternal;
internal static class ModelCacheReceiver {
    internal static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,AutomaticDecompression=DecompressionMethods.None}){Timeout=Timeout.InfiniteTimeSpan};
    internal static async Task CopyVerified(Stream source,Stream target,long bytes,string sha,CancellationToken ct){
        if(bytes<=4||bytes>AiModelFiles.MaxPart)throw new InvalidDataException("GGUF size");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var header=new byte[4];await source.ReadExactlyAsync(header,ct);if(!header.AsSpan().SequenceEqual("GGUF"u8))throw new InvalidDataException("GGUF header");
        hash.AppendData(header);await target.WriteAsync(header,ct);
        var buffer=new byte[128*1024];long left=bytes-4;
        while(left>0){var n=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),ct);if(n==0)throw new EndOfStreamException();hash.AppendData(buffer,0,n);await target.WriteAsync(buffer.AsMemory(0,n),ct);left-=n;}
        if(await source.ReadAsync(buffer.AsMemory(0,1),ct)!=0||!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("GGUF integrity");
    }
    static void CheckDirectory(string path){if(!Directory.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Unsafe model directory");}
    static void EnsureDirectory(string path){if(!Directory.Exists(path))Directory.CreateDirectory(path);CheckDirectory(path);}
    internal static async Task Install(string lease,Func<string,int,string,CancellationToken,Task> receive,CancellationToken ct){
        if(!Guid.TryParseExact(lease,"N",out _))throw new InvalidDataException("Invalid lease");
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);if(string.IsNullOrWhiteSpace(home))throw new IOException("No user profile");
        CheckDirectory(home);var root=Path.Combine(home,".lmstudio");CheckDirectory(root);
        var models=Path.Combine(root,"models");CheckDirectory(models);
        var publisher=Path.Combine(models,AiModelFiles.Publisher);EnsureDirectory(publisher);
        var destination=Path.Combine(publisher,AiModelFiles.Repository);
        if(Directory.Exists(destination)||File.Exists(destination))throw new IOException("Model directory already exists; no overwrite");
        var stagingRoot=Path.Combine(root,"f5-model-stage");EnsureDirectory(stagingRoot);
        var staging=Path.Combine(stagingRoot,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
        try{
            for(int i=0;i<AiModelFiles.Parts.Length;i++){ct.ThrowIfCancellationRequested();CheckDirectory(staging);await receive(lease,i,Path.Combine(staging,AiModelFiles.Parts[i].Name),ct);}
            ct.ThrowIfCancellationRequested();CheckDirectory(home);CheckDirectory(root);CheckDirectory(models);CheckDirectory(publisher);CheckDirectory(stagingRoot);CheckDirectory(staging);
            // Both shards are complete before LM Studio can see the model directory.
            Directory.Move(staging,destination);
        }finally{if(Directory.Exists(staging))try{CheckDirectory(stagingRoot);CheckDirectory(staging);Directory.Delete(staging,true);}catch{}}
    }
    internal static async Task SelfTest(){
        var fixture="GGUFfixture"u8.ToArray();var hash=Convert.ToHexString(SHA256.HashData(fixture));
        using var source=new MemoryStream(fixture);using var output=new MemoryStream();await CopyVerified(source,output,fixture.Length,hash,CancellationToken.None);
        if(!fixture.SequenceEqual(output.ToArray()))throw new Exception("GGUF receiver copy");
        async Task Reject(byte[] data,long size,string sha){using var s=new MemoryStream(data);using var t=new MemoryStream();try{await CopyVerified(s,t,size,sha,CancellationToken.None);}catch(IOException){return;}catch(InvalidDataException){return;}throw new Exception("GGUF accepted invalid input");}
        await Reject(fixture,fixture.Length+1,hash);await Reject(fixture,fixture.Length,new string('0',64));await Reject("BAD!fixture"u8.ToArray(),fixture.Length,hash);await Reject(fixture,fixture.Length-1,hash);
        Console.WriteLine("PASS: model cache receiver stream integrity");
    }
}
