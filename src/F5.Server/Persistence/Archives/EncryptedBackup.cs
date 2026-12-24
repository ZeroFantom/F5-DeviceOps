using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class ServerDataSafety {
    const int BackupChunk=1024*1024;
    const long MaxEncryptedData=64L*1024*1024*1024;
    const int MaxEncryptedFiles=100000;
    static ReadOnlySpan<byte> BackupMagic=>"F5BK0001"u8;
    // The operator supplies a separately stored random 256-bit key through redirected stdin only.
    internal static byte[] ReadBackupKey(){
        if(!Console.IsInputRedirected)throw new InvalidDataException("Требуется ключ из защищённого источника через stdin.");
        var chars=new char[44];var bytes=new byte[32];bool ok=false;
        try{
            if(Console.In.ReadBlock(chars,0,chars.Length)!=chars.Length||
               !Convert.TryFromBase64Chars(chars,bytes,out var length)||length!=32)
                throw new InvalidDataException("Ключ должен содержать 32 случайных байта в Base64.");
            int end=Console.In.Read();
            if(end=='\r')end=Console.In.Read();
            if(end=='\n')end=Console.In.Read();
            if(end!=-1)throw new InvalidDataException("Недопустимый формат ключа.");
            ok=true;return bytes;
        }finally{Array.Clear(chars);if(!ok)CryptographicOperations.ZeroMemory(bytes);}
    }
    static void CheckEncryptedManifest(SnapshotManifest manifest){
        if(string.IsNullOrWhiteSpace(manifest.version)||manifest.utc==default||manifest.files==null||
           manifest.files.Length is <1 or >MaxEncryptedFiles||
           !manifest.files.Any(x=>x!=null&&x.Path==F5.Shared.DeviceOpsDefaults.Storage.DatabaseName))throw new InvalidDataException("Invalid backup manifest");
        ValidateClubFolders(manifest);
        long total=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in manifest.files){
            if(file==null||string.IsNullOrEmpty(file.Path)||file.Path.Length>4096||!seen.Add(file.Path)||
               file.Path.Contains('\\')||file.Path.Contains(':')||file.Path.Split('/').Any(x=>x.Length==0||x=="."||x==".."||x.EndsWith('.')||x.EndsWith(' ')||x.Any(char.IsControl))||
               file.Path.Equals(Marker,StringComparison.OrdinalIgnoreCase)||file.Path.Equals(LockName,StringComparison.OrdinalIgnoreCase)||
               file.Sha256 is not {Length:64}||!file.Sha256.All(Uri.IsHexDigit)||
               file.Bytes<0||file.Bytes>MaxEncryptedData-total)throw new InvalidDataException("Invalid backup entry");
            total+=file.Bytes;
        }
    }
    // Per-archive AES-256 key derived by HKDF from a fresh 256-bit salt.
    // Every record has an independent GCM tag; authenticated counter and length bind ordering.
    // The final authenticated zero-length record and EOF detect truncation and appended bytes.
    sealed class BackupCipher:IDisposable{
        readonly AesGcm aes;
        readonly byte[] header;
        ulong sequence;
        internal BackupCipher(byte[] key,byte[] header){
            this.header=header;
            var derived=HKDF.DeriveKey(HashAlgorithmName.SHA256,key,32,header[8..],"F5 encrypted backup v1"u8.ToArray());
            try{aes=new AesGcm(derived,16);}finally{CryptographicOperations.ZeroMemory(derived);}
        }
        void Parameters(int length,Span<byte> nonce,Span<byte> aad){
            if(sequence==ulong.MaxValue)throw new InvalidDataException("Record counter exhausted");
            nonce.Clear();BinaryPrimitives.WriteUInt64BigEndian(nonce[4..],sequence);
            header.AsSpan().CopyTo(aad);BinaryPrimitives.WriteUInt64BigEndian(aad[40..],sequence++);
            BinaryPrimitives.WriteInt32BigEndian(aad[48..],length);
        }
        internal void Write(Stream output,ReadOnlySpan<byte> plain,Span<byte> cipher){
            Span<byte> nonce=stackalloc byte[12],aad=stackalloc byte[52],tag=stackalloc byte[16];
            Parameters(plain.Length,nonce,aad);
            aes.Encrypt(nonce,plain,cipher[..plain.Length],tag,aad);
            output.Write(cipher[..plain.Length]);output.Write(tag);
        }
        internal void Read(Stream input,Span<byte> plain,Span<byte> cipher){
            Span<byte> nonce=stackalloc byte[12],aad=stackalloc byte[52],tag=stackalloc byte[16];
            Parameters(plain.Length,nonce,aad);
            input.ReadExactly(cipher[..plain.Length]);input.ReadExactly(tag);
            aes.Decrypt(nonce,cipher[..plain.Length],tag,plain,aad);
        }
        public void Dispose()=>aes.Dispose();
    }
    static void WriteEncrypted(Stream output,string source,SnapshotManifest manifest,byte[] key){
        CheckEncryptedManifest(manifest);
        var header=new byte[40];BackupMagic.CopyTo(header);RandomNumberGenerator.Fill(header.AsSpan(8));
        output.Write(header);
        using var crypt=new BackupCipher(key,header);
        var meta=JsonSerializer.SerializeToUtf8Bytes(manifest);
        var plain=new byte[BackupChunk];
        try{
            if(meta.Length<1||meta.Length>MaxMarkerBytes)throw new InvalidDataException("Invalid backup manifest length");
            var cipher=new byte[Math.Max(BackupChunk,meta.Length)];
            Span<byte> length=stackalloc byte[4];BinaryPrimitives.WriteInt32BigEndian(length,meta.Length);output.Write(length);
            crypt.Write(output,meta,cipher);
            foreach(var entry in manifest.files){
                var path=Path.Combine(source,entry.Path.Replace('/',Path.DirectorySeparatorChar));
                CheckAncestors(path);
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=entry.Bytes)throw new InvalidDataException("Snapshot changed");
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long remaining=entry.Bytes;
                while(remaining>0){
                    int n=(int)Math.Min(remaining,BackupChunk);input.ReadExactly(plain.AsSpan(0,n));
                    hash.AppendData(plain.AsSpan(0,n));crypt.Write(output,plain.AsSpan(0,n),cipher);remaining-=n;
                }
                if(input.ReadByte()!=-1||!Convert.ToHexString(hash.GetHashAndReset()).Equals(entry.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Snapshot changed");
            }
            crypt.Write(output,ReadOnlySpan<byte>.Empty,cipher);
        }finally{CryptographicOperations.ZeroMemory(meta);CryptographicOperations.ZeroMemory(plain);}
    }
    // The archive can have been created on another OS. Reject Windows device aliases and
    // overly deep trees before creating any files, even when staging on a Unix test host.
    static void ValidateClubFolders(SnapshotManifest manifest){
        if(manifest.emptyClubFolders==null)return; // Older snapshots only recorded files.
        if(manifest.emptyClubFolders.Length>MaxEncryptedFiles)throw new InvalidDataException("Слишком много папок клуба.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in manifest.emptyClubFolders){
            if(path==null||path.Length>4096||!path.StartsWith("club-files/",StringComparison.Ordinal)||
               !seen.Add(path)||path.Contains('\\')||path.Contains(':')||
               path.Split('/').Any(p=>p.Length==0||p is "." or ".."||p.EndsWith('.')||p.EndsWith(' ')||p.Any(char.IsControl)))
                throw new InvalidDataException("Недопустимое имя папки клуба.");
            CheckRestoreName(path);
        }
    }
    static void CheckRestoreName(string path){
        var parts=path.Split('/');
        if(parts.Length>128)throw new InvalidDataException("Слишком глубокий каталог снимка.");
        foreach(var part in parts){
            var name=part.Split('.',2)[0].TrimEnd(' ').ToUpperInvariant();
            if(part.Length>255||part.IndexOfAny(['<','>','"','|','?','*'])>=0||
               name is "AUX" or "CON" or "PRN" or "NUL" or "CONIN$" or "CONOUT$"||
               (name.Length==4&&(name.StartsWith("COM",StringComparison.Ordinal)||name.StartsWith("LPT",StringComparison.Ordinal))&&
                "0123456789¹²³".Contains(name[3])))
                throw new InvalidDataException("Недопустимое имя файла в снимке.");
        }
    }
    static SnapshotManifest ReadEncrypted(Stream input,byte[] key,string? stage=null){
        var header=new byte[40];input.ReadExactly(header);
        if(!header.AsSpan(0,8).SequenceEqual(BackupMagic))throw new InvalidDataException("Unknown backup format");
        using var crypt=new BackupCipher(key,header);
        Span<byte> length=stackalloc byte[4];input.ReadExactly(length);
        int size=BinaryPrimitives.ReadInt32BigEndian(length);
        if(size<1||size>MaxMarkerBytes)throw new InvalidDataException("Invalid backup manifest length");
        var meta=new byte[size];var cipher=new byte[Math.Max(size,BackupChunk)];var plain=new byte[BackupChunk];
        try{
            crypt.Read(input,meta,cipher);
            var manifest=JsonSerializer.Deserialize<SnapshotManifest>(meta)??throw new InvalidDataException("Missing backup manifest");
            CheckEncryptedManifest(manifest);
            if(stage!=null)foreach(var entry in manifest.files)CheckRestoreName(entry.Path);
            foreach(var entry in manifest.files){
                using var output=stage==null?null:CreateStagedFile(stage,entry.Path);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long remaining=entry.Bytes;
                while(remaining>0){
                    int n=(int)Math.Min(remaining,BackupChunk);crypt.Read(input,plain.AsSpan(0,n),cipher);
                    output?.Write(plain,0,n);
                    hash.AppendData(plain.AsSpan(0,n));remaining-=n;
                }
                if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(entry.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Backup checksum mismatch");
                output?.Flush(true);
            }
            crypt.Read(input,Span<byte>.Empty,cipher);
            if(input.ReadByte()!=-1)throw new InvalidDataException("Trailing backup data");
            if(stage!=null){
                using var marker=CreateStagedFile(stage,Marker);
                marker.Write(meta);marker.Flush(true);
            }
            return manifest;
        }finally{CryptographicOperations.ZeroMemory(meta);CryptographicOperations.ZeroMemory(plain);}
    }
    /// <summary>Проверяет и извлекает архив в новый изолированный каталог без запуска сервера.</summary>
    internal static void StageEncryptedBackup(string archive,string destination,byte[] key){
        archive=Path.GetFullPath(archive);
        StageVerified(archive,destination,stage=>{
            using var input=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read);
            return ReadEncrypted(input,key,stage);
        });
    }
    internal static void VerifyEncryptedBackup(string archive,byte[] key){
        CheckAncestors(archive);
        using var input=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read);
        ReadEncrypted(input,key);
    }
    internal static void ExportEncryptedBackup(string source,string archive,byte[] key){
        source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));archive=Path.GetFullPath(archive);
        var parent=Path.GetDirectoryName(archive)??throw new InvalidDataException("Missing archive directory");
        if(Within(archive,source)||Within(archive,DataDirectory())||!Directory.Exists(source)||!Directory.Exists(parent)||
           File.Exists(archive)||Directory.Exists(archive)||!Path.GetExtension(archive).Equals(".f5backup",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Archive must be a new .f5backup outside source and live data");
        CheckAncestors(source);CheckAncestors(parent);
        using var locked=Lock(source);
        var manifest=VerifyLocked(source);
        var temp=Path.Combine(parent,".f5-export-"+Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;WriteEncrypted(output,source,manifest,key);output.Flush(true);
            }
            VerifyEncryptedBackup(temp,key);
            File.Move(temp,archive,false);owned=false;
        }finally{if(owned)try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
