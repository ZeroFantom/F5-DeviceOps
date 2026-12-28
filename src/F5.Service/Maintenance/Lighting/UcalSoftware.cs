using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

// Prepare only writes the ZIP. The separate, explicit install command uses
// the same pins and stages the verified member in a private service folder.
internal static partial class UcalSoftware {
    const string Source="https://img.redragon.ru/data/files/20250327/ba174937.zip";
    const string ArchiveName="UCAL-K673RGB-PRO-2.0.zip";
    const string Member="Redragon K673RGB-PRO Setup v2.0 20240910.exe";
    sealed record Package(int ZipBytes,string ZipSha,int SetupBytes,string SetupSha,
        string Url=Source,string Archive=ArchiveName,string Installer=Member);
    // Official ELF (71664). Never reuse the UCAL zip or stage a file supplied by the UI.
    static readonly Package Elf=new(2725817,"E1E0CA3BB524F0855C2B42D08408355A569A110533DB9AA184DF3AB3FE9B3A3E",
        2845078,"730133497012ECE3CC983185653A9E89188B53B47BF22DA1165F97CFCB7F4672",
        "https://img.redragon.ru/data/files/20231227/e26d52ee.zip","ELF-K649-RGB-1.6.6.zip","Redragon K649-RGB Setup V1.6.6 20230302.exe");
    static readonly Package Vendor=new(4523611,"BC22FF7E5FAF1D38210AEB3F77D940118DD0E3E88C054488622FA7E17BB06FD3",
        4642058,"59B278F0004FF14591DDECA1B39CBFD4B1E980BB0180C1670EDBC4CB9909FDB8");
    static readonly SemaphoreSlim Gate=new(1,1);

    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo {public long Allocated,Length;public uint Links;public byte DeletePending,Directory;}
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileStandardInfo info,uint size);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern bool CreateHardLinkW(string link,string existing,IntPtr reserved);

    static void RequireFolder(string path){
        if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Неверный каталог кэша Redragon.");
        var chain=new Stack<string>();
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        while(chain.TryPop(out var item))
            if((File.GetAttributes(item)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=FileAttributes.Directory)
                throw new IOException("Перенаправления в пути к кэшу Redragon запрещены.");
    }
    static string CachePath(string root,Package pin){
        RequireFolder(root);
        foreach(var name in new[]{"cache","redragon"}){
            root=Path.Combine(root,name);
            Directory.CreateDirectory(root);
            RequireFolder(root);
        }
        return Path.Combine(root,pin.Archive);
    }
    static void SingleFile(FileStream file){
        if(!OperatingSystem.IsWindows()||
           !GetFileInformationByHandleEx(file.SafeFileHandle,1,out var info,(uint)Marshal.SizeOf<FileStandardInfo>())||
           info is not {Links:1,DeletePending:0,Directory:0})throw new IOException("Не подтверждён обычный файл кэша Redragon.");
    }
    static async Task<byte[]> ReadBounded(Stream stream,int length,CancellationToken ct){
        var bytes=new byte[length];
        try{await stream.ReadExactlyAsync(bytes,ct);}
        catch(EndOfStreamException){throw new InvalidDataException("Получен неполный пакет Redragon.");}
        if(await stream.ReadAsync(new byte[1],ct)!=0)throw new InvalidDataException("Размер пакета Redragon превышает ожидаемый.");
        return bytes;
    }
    static async Task<byte[]> Verify(byte[] bytes,Package pin,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(bytes.Length!=pin.ZipBytes||Convert.ToHexString(SHA256.HashData(bytes))!=pin.ZipSha)
            throw new InvalidDataException("Не совпадает размер или SHA-256 архива Redragon.");
        using var zip=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
        if(zip.Entries.Count!=1)throw new InvalidDataException("Изменился состав архива Redragon.");
        var exe=zip.Entries[0];
        if(exe.FullName!=pin.Installer||exe.Length!=pin.SetupBytes||
           ((FileAttributes)exe.ExternalAttributes&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=0||
           ((exe.ExternalAttributes>>16)&0xf000) is not (0 or 0x8000))
            throw new InvalidDataException("Не подтверждён файл установки Redragon.");
        using var stream=exe.Open();
        var content=await ReadBounded(stream,pin.SetupBytes,ct);
        if(Convert.ToHexString(SHA256.HashData(content))!=pin.SetupSha)
            throw new InvalidDataException("Не совпадает SHA-256 программы Redragon.");
        return content;
    }
    static async Task<byte[]> Download(Package pin,CancellationToken ct){
        using var http=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,MaxResponseDrainSize=0}){
            Timeout=Timeout.InfiniteTimeSpan
        };
        using var response=await http.GetAsync(pin.Url,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri?.AbsoluteUri!=pin.Url||
           response.Content.Headers.ContentLength is long size&&size!=pin.ZipBytes)
            throw new IOException("Источник Redragon недоступен или пакет изменился.");
        await using var input=await response.Content.ReadAsStreamAsync(ct);
        return await ReadBounded(input,pin.ZipBytes,ct);
    }
    static async Task<bool> Cached(string path,Package pin,CancellationToken ct){
        RequireFolder(Path.GetDirectoryName(path)!);
        FileAttributes attrs;
        try{attrs=File.GetAttributes(path);}
        catch(FileNotFoundException){return false;}
        if((attrs&(FileAttributes.Device|FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
            throw new IOException("Ссылки в кэше Redragon запрещены.");
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        SingleFile(file);
        if(file.Length!=pin.ZipBytes)return false;
        try{await Verify(await ReadBounded(file,pin.ZipBytes,ct),pin,ct);return true;}
        catch(InvalidDataException){return false;}
    }
    static async Task<string> Cache(string root,Package pin,Func<CancellationToken,Task<byte[]>> fetch,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var path=CachePath(root,pin);
        if(await Cached(path,pin,ct))return path;
        var bytes=await fetch(ct);
        await Verify(bytes,pin,ct);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".part";
        bool created=false;
        try{
            RequireFolder(Path.GetDirectoryName(path)!);
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                created=true;
                SingleFile(output);
                await output.WriteAsync(bytes,ct);
                output.Flush(true);
            }
            if(!await Cached(temp,pin,ct))throw new IOException("Проверка записи в кэш Redragon не пройдена.");
            if(await Cached(path,pin,ct))return path;
            ct.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
            created=false;
            return path;
        }finally{
            if(created){
                RequireFolder(Path.GetDirectoryName(path)!);
                File.Delete(temp);
            }
        }
    }
    internal static async Task<string> Prepare(bool elf,CancellationToken cancel){
        var pin=elf?Elf:Vendor;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try{
            await Gate.WaitAsync(limit.Token);
            try{
                var path=await Cache(Operations.Root,pin,ct=>Download(pin,ct),limit.Token);
                return $"Redragon {pin.Archive} · SHA-256 архива и установщика проверены. Архив сохранён в {path}. Установка не запускалась.";
            }finally{Gate.Release();}
        }catch(OperationCanceledException)when(!cancel.IsCancellationRequested){
            throw new TimeoutException("За 60 секунд не удалось подготовить архив Redragon.");
        }
    }

    internal static void SelfTest(){
        static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
        var data="inert fixture"u8.ToArray();
        byte[] Fixture(params string[] names){
            using var memory=new MemoryStream();
            using(var zip=new ZipArchive(memory,ZipArchiveMode.Create,true)){
                foreach(var name in names){
                    using var output=zip.CreateEntry(name).Open();
                    output.Write(data);
                }
            }
            return memory.ToArray();
        }
        var bytes=Fixture(Member);
        if(Elf.Archive==Vendor.Archive||Elf.Installer==Vendor.Installer||Elf.Url==Vendor.Url)
            throw new InvalidOperationException("Keyboard package isolation");
        var pin=new Package(bytes.Length,Hash(bytes),data.Length,Hash(data));
        static void Reject(Func<Task> run){
            try{run().GetAwaiter().GetResult();throw new Exception("Untrusted UCAL package accepted");}
            catch(InvalidDataException){}
        }
        foreach(var bad in new[]{pin with{ZipBytes=0},pin with{ZipSha=""},pin with{SetupBytes=0},pin with{SetupSha=""}})
            Reject(()=>Verify(bytes,bad,default));
        foreach(var bad in new[]{Fixture(Elf.Installer),Fixture("../"+Member),Fixture(Member,Member),Fixture("other.exe")})
            Reject(()=>Verify(bad,pin with{ZipBytes=bad.Length,ZipSha=Hash(bad)},default));
        Reject(()=>ReadBounded(new MemoryStream(data),data.Length-1,default));
        Reject(()=>ReadBounded(new MemoryStream(data),data.Length+1,default));
        if(OperatingSystem.IsWindows()){
            var root=Directory.CreateTempSubdirectory("f5-ucal-");
            try{
                int calls=0;
                string Run()=>Cache(root.FullName,pin,_=>{calls++;return Task.FromResult(bytes);},default).GetAwaiter().GetResult();
                var path=Run();
                if(Run()!=path||calls!=1||Directory.EnumerateFiles(root.FullName,"*",SearchOption.AllDirectories).Count()!=1)
                    throw new Exception("UCAL cache reuse");
                File.WriteAllText(path,"outdated");
                Reject(()=>Cache(root.FullName,pin,_=>Task.FromResult(data),default));
                if(File.ReadAllText(path)!="outdated"||Run()!=path||calls!=2||!File.ReadAllBytes(path).SequenceEqual(bytes))
                    throw new Exception("UCAL invalid replacement");
                if(!CreateHardLinkW(Path.Combine(root.FullName,"alias"),path,IntPtr.Zero))
                    throw new IOException("UCAL hard link fixture creation failed");
                try{Run();throw new Exception("UCAL hard link accepted");}catch(IOException){}
                try{Prepare(false,new CancellationToken(true)).GetAwaiter().GetResult();throw new Exception("Ignored cancellation");}
                catch(OperationCanceledException){}
            }finally{root.Delete(true);}
        }
        Console.WriteLine("PASS: UCAL package size and SHA-256, single member, atomic cache and cancellation");
    }
}
