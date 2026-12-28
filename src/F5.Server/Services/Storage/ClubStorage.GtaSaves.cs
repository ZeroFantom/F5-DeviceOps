using F5.Shared;
using System.Security.Cryptography;

sealed partial class ClubStorage {
    // Reserved under the club's protected directory, outside the file browser.
    const string GtaFolder=".f5-gta6";
    const string GtaStarter="gta6-base.zip",GtaLan="gta6-lan.json";
    const string GtaLanguage="gta6-vice-link-language.txt";
    internal const int MaxGtaBaseBytes=8*1024*1024;
    static string GtaDirectory(Saved cfg,bool create){
        var parent=Resolve(cfg,"F5-DeviceOps/clubs/"+Slug(cfg.Club));
        var folder=Path.Combine(parent,GtaFolder);
        if(create)Directory.CreateDirectory(folder);
        CheckNotLink(folder);
        return folder;
    }

    // Keep an untouched factory starter on each configured volume. The owner's
    // active copy lives in dataDir and may be replaced only by the owner endpoint.
    const string FactoryHash="794F936613BB8B57D6A2348C651B3677C6DBF22C987D6D3EF252F6B76B5D8382";
    static async Task<bool> InstallStarter(string folder,CancellationToken ct){
        CheckNotLink(folder);
        var target=Path.Combine(folder,GtaStarter);
        using(var current=OpenSave(target))if(current!=null)return false;
        using var source=typeof(ClubStorage).Assembly.GetManifestResourceStream("F5.Server.Gta6Starter.zip")??throw new InvalidDataException();
        if(source.Length is <=0 or >MaxGtaBaseBytes)throw new InvalidDataException();
        var bytes=new byte[source.Length];
        await source.ReadExactlyAsync(bytes,ct);
        if(Convert.ToHexString(SHA256.HashData(bytes))!=FactoryHash)throw new InvalidDataException();
        GtaSaveArchive.ValidateBase(bytes);
        try{
            await PublishGtaFile(folder,target,bytes,false,()=>true,ct);
            return true;
        }catch(IOException) when(File.Exists(target)){return false;} // A concurrent first run won.
    }
    internal Task<bool> InstallStarter(CancellationToken ct)=>InstallStarter(dataDir,ct);
    static Task<bool> PrepareGuestStorage(Saved cfg,CancellationToken ct)=>InstallStarter(GtaDirectory(cfg,true),ct);
    internal Task<bool> PrepareGuestStorage(string club,CancellationToken ct)=>With(club,cfg=>PrepareGuestStorage(cfg,ct),ct);

    static FileStream? OpenSave(string path){
        try{CheckNotLink(path);}catch(FileNotFoundException){return null;}
        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,true);
    }
    internal sealed record GtaSave(byte[] Bytes,DateTimeOffset UpdatedAt,int Slots);
    static async Task<GtaSave?> ReadSave(string path,CancellationToken ct,bool starter=false){
        ct.ThrowIfCancellationRequested();
        await using var file=OpenSave(path);
        if(file==null)return null;
        var length=file.Length;
        if(length<=0||length>(starter?MaxGtaBaseBytes:GtaSaveArchive.MaxArchiveBytes))throw new InvalidDataException();
        var bytes=new byte[length];
        await file.ReadExactlyAsync(bytes,ct);
        if(starter)GtaSaveArchive.ValidateBase(bytes);
        int slots=starter?1:GtaSaveArchive.CountSlots(bytes);
        // Read time and size from the same open version, even if a save was just replaced.
        return new(bytes,File.GetLastWriteTimeUtc(file.SafeFileHandle),slots);
    }

    // Only the exact persisted JSON value true enables hosting after a restart.
    internal bool LoadGtaLan(){
        try{
            CheckNotLink(dataDir);
            using var file=OpenSave(Path.Combine(dataDir,GtaLan));
            if(file?.Length!=4)return false;
            Span<byte> value=stackalloc byte[4];file.ReadExactly(value);
            return value.SequenceEqual("true"u8);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){return false;}
    }
    internal async Task<byte[]?> GtaBase(CancellationToken ct){
        CheckNotLink(dataDir);
        return (await ReadSave(Path.Combine(dataDir,GtaStarter),ct,true))?.Bytes;
    }
    internal Task<GtaSave?> GtaProgress(string club,Guid profile,CancellationToken ct)=>With(club,cfg=>{
        string folder;
        try{folder=GtaDirectory(cfg,false);}catch(FileNotFoundException){return Task.FromResult<GtaSave?>(null);}
        return ReadSave(Path.Combine(folder,profile.ToString("N")+".zip"),ct);
    },ct);

    internal enum SaveOutcome { Stored, Stale, Revoked }
    static async Task<SaveOutcome> PublishGtaFile(string folder,string target,byte[] bytes,bool overwrite,Func<bool> authorized,CancellationToken ct){
        CheckNotLink(folder);
        var temp=Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part");
        bool created=false;
        try{
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                created=true;
                await output.WriteAsync(bytes,ct);
                output.Flush(true);
            }
            CheckNotLink(folder);
            ct.ThrowIfCancellationRequested();
            if(!authorized())return SaveOutcome.Revoked;
            File.Move(temp,target,overwrite);
            created=false;
            return SaveOutcome.Stored;
        }finally{if(created)File.Delete(temp);}
    }

    internal Task<SaveOutcome> StoreGtaBase(byte[] bytes,Func<bool> authorized,CancellationToken ct)=>
        PublishGtaFile(dataDir,Path.Combine(dataDir,GtaStarter),bytes,true,authorized,ct);

    readonly SemaphoreSlim gtaLanChanges=new(1,1);
    internal async Task<SaveOutcome> StoreGtaLan(bool enabled,Func<bool> authorized,Action<bool> apply,CancellationToken ct){
        await gtaLanChanges.WaitAsync(ct);
        try{
            var json=enabled?"true"u8.ToArray():"false"u8.ToArray();
            var result=await PublishGtaFile(dataDir,Path.Combine(dataDir,GtaLan),json,true,authorized,ct);
            if(result==SaveOutcome.Stored)apply(enabled);
            return result;
        }finally{gtaLanChanges.Release();}
    }

    internal sealed record ViceLinkLanguages(string Club, string Station){
        internal string Effective => Station=="inherit" ? Club : Station;
    }

    internal static bool SupportsViceLinkLanguage(string? language, bool station=false) =>
        language is "keep" or "en" or "ar" || language=="ru" && ViceLinkEdition.Russian || station && language=="inherit";

    // Only canonical registration IDs can contribute to the filename, never a station name or a request path.
    string LanguageFile(Guid? station) => Path.Combine(dataDir,
        station is {} id ? $"gta6-vice-link-{id:N}.txt" : GtaLanguage);

    /// <summary>Отсутствие правила для станции означает наследование. «Оставить как есть» запрещает изменение даже при активной политике клуба.</summary>
    string ReadLanguage(Guid? station){
        CheckNotLink(dataDir);
        using var file=OpenSave(LanguageFile(station));
        if(file==null)return station.HasValue?"inherit":ViceLinkEdition.Russian?"ru":"keep";
        var length=file.Length;
        if(length is not (2 or 4 or 7))return "keep";
        Span<byte> bytes=stackalloc byte[(int)length];
        file.ReadExactly(bytes);
        var language=System.Text.Encoding.ASCII.GetString(bytes);
        return SupportsViceLinkLanguage(language,station.HasValue)?language:"keep";
    }

    /// <summary>Оба значения относятся к одному моменту времени, даже если два владельца одновременно меняют правила.</summary>
    internal async Task<ViceLinkLanguages> ViceLinkLanguage(Guid? station,CancellationToken ct){
        await gtaLanChanges.WaitAsync(ct);
        try{return new(ReadLanguage(null),station.HasValue?ReadLanguage(station):"inherit");}
        finally{gtaLanChanges.Release();}
    }

    /// <summary>Сверяет выбор владельца и язык клуба под общей блокировкой. Разрешение на LAN хранится независимо.</summary>
    internal async Task<SaveOutcome> StoreViceLinkLanguage(string language,string expected,Func<bool> authorized,
        CancellationToken ct,Guid? station=null,string? expectedClub=null){
        if(!SupportsViceLinkLanguage(language,station.HasValue)||!SupportsViceLinkLanguage(expected,station.HasValue)||
           (station.HasValue?!SupportsViceLinkLanguage(expectedClub):expectedClub!=null))throw new InvalidDataException();
        await gtaLanChanges.WaitAsync(ct);
        try{
            if(!authorized())return SaveOutcome.Revoked;
            if(ReadLanguage(station)!=expected||station.HasValue&&ReadLanguage(null)!=expectedClub)return SaveOutcome.Stale;
            var bytes=System.Text.Encoding.ASCII.GetBytes(language);
            return await PublishGtaFile(dataDir,LanguageFile(station),bytes,true,authorized,ct);
        }finally{gtaLanChanges.Release();}
    }

    internal async Task<SaveOutcome> StoreGtaProgress(string club,Guid profile,byte[] bytes,string? expected,Func<bool> authorized,CancellationToken ct){
        // Serialize the version check and rename. A null expected hash means create only.
        await fileWrites.WaitAsync(ct);
        try{
            return await With(club,async cfg=>{
                if(!authorized())return SaveOutcome.Revoked;
                var folder=GtaDirectory(cfg,true);
                var target=Path.Combine(folder,profile.ToString("N")+".zip");
                await using(var current=OpenSave(target)){
                    if(current!=null&&current.Length is <=0 or >GtaSaveArchive.MaxArchiveBytes)throw new InvalidDataException();
                    var actual=current==null?null:Convert.ToHexString(await SHA256.HashDataAsync(current,ct));
                    if(actual!=expected)return SaveOutcome.Stale;
                }
                return await PublishGtaFile(folder,target,bytes,expected!=null,authorized,ct);
            },ct);
        }finally{fileWrites.Release();}
    }
}
