using System.Net;
using System.Security.Cryptography;
using F5.Shared;
namespace F5.AgentInternal;
internal static class ModelCacheReceiver {
    internal static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,AutomaticDecompression=DecompressionMethods.None}){Timeout=Timeout.InfiniteTimeSpan};
    // Only the existing model-file transfer uses a direct, server-scoped connection.
    // Station commands, heartbeats and signals still go through the local service IPC.
    internal static HttpClient? PinnedClient(Uri origin,string? pin){
        if(pin==null)return null;
        var handler=LocalTls.Handler(origin,pin);
        handler.AutomaticDecompression=DecompressionMethods.None;
        return new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    internal static async Task CopyVerified(Stream source,Stream target,long bytes,string sha,CancellationToken ct){
        if(bytes<=4||bytes>AiModelFiles.MaxPart)throw new InvalidDataException("GGUF size");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var header=new byte[4];await source.ReadExactlyAsync(header,ct);if(!header.AsSpan().SequenceEqual("GGUF"u8))throw new InvalidDataException("GGUF header");
        hash.AppendData(header);await target.WriteAsync(header,ct);
        var buffer=new byte[128*1024];long left=bytes-4;
        while(left>0){var n=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),ct);if(n==0)throw new EndOfStreamException();hash.AppendData(buffer,0,n);await target.WriteAsync(buffer.AsMemory(0,n),ct);left-=n;}
        if(await source.ReadAsync(buffer.AsMemory(0,1),ct)!=0||!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("GGUF integrity");
    }
    internal static async Task<bool> Verify(Stream f,string sha,CancellationToken ct){
        if(!f.CanSeek||f.Length<=4||f.Length>AiModelFiles.MaxPart)return false;
        f.Position=0;var h=new byte[4];await f.ReadExactlyAsync(h,ct);if(!h.AsSpan().SequenceEqual("GGUF"u8))return false;
        f.Position=0;return Convert.ToHexString(await SHA256.HashDataAsync(f,ct)).Equals(sha,StringComparison.OrdinalIgnoreCase);
    }
    internal static (long Start,long Total) Plan(HttpResponseMessage r,long offset,long max){
        if(r.Content.Headers.ContentLength is not long length||length<=0||length>max)throw new InvalidDataException("Model response length");
        if(r.StatusCode==HttpStatusCode.OK)return(0,length);
        var range=r.Content.Headers.ContentRange;
        if(r.StatusCode==HttpStatusCode.PartialContent&&offset>0&&range?.Unit=="bytes"&&range.From==offset&&range.To is long end&&range.Length is long total&&total<=max&&total>offset&&end==total-1&&length==total-offset)return(offset,total);
        throw new InvalidDataException("Model response range");
    }
    internal static async Task CopyRemaining(Stream source,Stream target,long total,long offset,CancellationToken ct){
        if(total<=0||total>AiModelFiles.MaxPart||offset<0||offset>=total||target.Position!=offset)throw new InvalidDataException("Transfer bounds");
        var buffer=new byte[128*1024];long left=total-offset;
        while(left>0){var n=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),ct);if(n==0)throw new EndOfStreamException();await target.WriteAsync(buffer.AsMemory(0,n),ct);left-=n;}
        if(await source.ReadAsync(buffer.AsMemory(0,1),ct)!=0)throw new InvalidDataException("Unexpected extra bytes");
    }
    internal static void CheckFile(string path){if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new InvalidDataException("Unsafe model file");}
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
        var lockPath=Path.Combine(stagingRoot,"qwen7b.lock");if(File.Exists(lockPath))CheckFile(lockPath);
        using var guard=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var staging=Path.Combine(stagingRoot,"qwen7b-"+AiModelFiles.Parts[0].Sha256);EnsureDirectory(staging);
        var allowed=AiModelFiles.Parts.Select(x=>x.Name).Append("LICENSE").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in Directory.EnumerateFileSystemEntries(staging)){if(!allowed.Contains(Path.GetFileName(entry)))throw new InvalidDataException("Unexpected staged entry");CheckFile(entry);}
        // Retain bounded partial shards across retries; license is fetched again each attempt.
        await receive(lease,AiModelFiles.LicenseIndex,Path.Combine(staging,"LICENSE"),ct);
        for(int i=0;i<AiModelFiles.Parts.Length;i++){ct.ThrowIfCancellationRequested();CheckDirectory(staging);await receive(lease,i,Path.Combine(staging,AiModelFiles.Parts[i].Name),ct);}
        ct.ThrowIfCancellationRequested();CheckDirectory(home);CheckDirectory(root);CheckDirectory(models);CheckDirectory(publisher);CheckDirectory(stagingRoot);CheckDirectory(staging);
        foreach(var part in AiModelFiles.Parts){var path=Path.Combine(staging,part.Name);CheckFile(path);await using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);if(!await Verify(f,part.Sha256,ct))throw new InvalidDataException("Staged shard hash mismatch");}
        var licensePath=Path.Combine(staging,"LICENSE");CheckFile(licensePath);
        await using(var license=new FileStream(licensePath,FileMode.Open,FileAccess.Read,FileShare.Read)){if(license.Length<=0||license.Length>AiModelFiles.MaxLicense)throw new InvalidDataException("License length");var bytes=new byte[(int)license.Length];await license.ReadExactlyAsync(bytes,ct);if(!AiModelFiles.LicenseValid(bytes))throw new InvalidDataException("License text");}
        foreach(var entry in Directory.EnumerateFileSystemEntries(staging)){if(!allowed.Contains(Path.GetFileName(entry)))throw new InvalidDataException("Unexpected staged entry");CheckFile(entry);}
        ct.ThrowIfCancellationRequested();Directory.Move(staging,destination);
    }
    internal static async Task SelfTest(){
        var fixture="GGUFfixture"u8.ToArray();var hash=Convert.ToHexString(SHA256.HashData(fixture));
        using var source=new MemoryStream(fixture);using var output=new MemoryStream();await CopyVerified(source,output,fixture.Length,hash,CancellationToken.None);
        if(!fixture.SequenceEqual(output.ToArray()))throw new Exception("GGUF receiver copy");
        async Task Reject(byte[] data,long size,string sha){using var s=new MemoryStream(data);using var t=new MemoryStream();try{await CopyVerified(s,t,size,sha,CancellationToken.None);}catch(IOException){return;}catch(InvalidDataException){return;}throw new Exception("GGUF accepted invalid input");}
        await Reject(fixture,fixture.Length+1,hash);await Reject(fixture,fixture.Length,new string('0',64));await Reject("BAD!fixture"u8.ToArray(),fixture.Length,hash);await Reject(fixture,fixture.Length-1,hash);
        using var suffix=new MemoryStream(fixture[5..]);using var resumed=new MemoryStream();await resumed.WriteAsync(fixture.AsMemory(0,5));await CopyRemaining(suffix,resumed,fixture.Length,5,CancellationToken.None);if(!await Verify(resumed,hash,CancellationToken.None))throw new Exception("GGUF resume integrity");
        using var partial=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(new byte[5])};partial.Content.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(5,9,10);
        if(Plan(partial,5,100)!=(5L,10L)||!AiModelFiles.TryOffset("bytes=5-",10,out var offset)||offset!=5||AiModelFiles.TryOffset("bytes=1-3",10,out _)||AiModelFiles.TryOffset("bytes=10-",10,out _))throw new Exception("GGUF range policy");
        bool reject=false;try{Plan(partial,4,100);}catch(InvalidDataException){reject=true;}if(!reject)throw new Exception("Wrong response range accepted");
        Console.WriteLine("PASS: model cache receiver stream integrity and resume");
    }
}
