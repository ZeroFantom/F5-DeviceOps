using System.IO.Compression;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace F5.Shared;

/// <summary>Wire format shared by the station and server. Only committed GTA story slots are transferable.</summary>
public static class GtaSaveArchive {
    /// <summary>Максимальный размер сжатого архива сохранений в байтах.</summary>
    public const int MaxArchiveBytes=32*1024*1024;
    /// <summary>Общие ограничения на объём распакованных данных и число файлов.</summary>
    internal const int MaxExpandedBytes=32*1024*1024, MaxEntries=256;
    static readonly UTF8Encoding Utf8=new(false,true);

    /// <summary>Validate the complete payload, including the contents and file count of every slot manifest.</summary>
    public static void Validate(byte[] bytes)=>Read(bytes);

    /// <summary>Validate the archive and count story slots independently of their blob counts.</summary>
    public static int CountSlots(byte[] bytes)=>Read(bytes).Keys.Select(path=>path[..25]).Distinct(StringComparer.Ordinal).Count();

    /// <summary>The club starter must contain exactly the supplied story slot, with no other progress.</summary>
    public static void ValidateBase(byte[] bytes)=>ReadBase(bytes);

    /// <summary>Извлекает проверенную клубную копию и отклоняет любые дополнительные сюжетные слоты.</summary>
    internal static Dictionary<string,byte[]> ReadBase(byte[] bytes){
        var files=Read(bytes);
        if(files.Keys.Any(path=>!path.StartsWith("SARC0011~f3ad39e1a05a846c/",StringComparison.Ordinal)))
            throw new InvalidDataException("Для клубного сохранения GTA 6 нужен один слот SARC0011.");
        return files;
    }

    // VODKA's container directory includes the FNV-1a hash of its exact ASCII name.
    /// <summary>Распознаёт прежнее короткое имя слота из префикса SARC и четырёх цифр.</summary>
    internal static bool Legacy(string name)=>name.Length==8&&name.StartsWith("SARC",StringComparison.Ordinal)
        &&name.AsSpan(4).IndexOfAnyExceptInRange('0','9')<0;

    /// <summary>Проверяет полное имя каталога слота и соответствие суффикса исходному имени.</summary>
    internal static bool Slot(string name){
        if(name.Length!=25||!Legacy(name[..8])||name[8]!='~')return false;
        ulong hash=0xcbf29ce484222325;
        foreach(char c in name.AsSpan(0,8))hash=unchecked((hash^c)*0x100000001b3);
        return name[9..]==hash.ToString("x16");
    }

    /// <summary>Возвращает положительный номер версии из имени каталога или ноль при неверном формате.</summary>
    internal static ulong VersionNumber(string name)=>name.Length is >=2 and <=21&&name[0]=='v'&&name[1]!='0'
        &&name.AsSpan(1).IndexOfAnyExceptInRange('0','9')<0&&ulong.TryParse(name.AsSpan(1),out var n)?n:0;

    /// <summary>Определяет предельный размер файла по его роли в слоте. Ноль означает недопустимое имя.</summary>
    internal static int FileLimit(string name)=>name switch {
        "manifest"=>4096,
        "blobs"=>4,
        _ when name.Length is 1 or 2&&name.All(char.IsAsciiDigit)&&(name.Length==1||name[0]!='0')=>8*1024*1024,
        _=>0
    };

    // The launcher stores name, display name and one UTF-8 string per numbered blob.
    // These are metadata only. None of the strings are ever used as file names.
    /// <summary>Сверяет имя слота и возвращает ожидаемое число блоков данных из манифеста.</summary>
    static int BlobCount(ReadOnlySpan<byte> data,string slot){
        int fields=0;
        while(!data.IsEmpty){
            if(data.Length<4)throw new InvalidDataException();
            var size=ReadInt32LittleEndian(data);
            if(size<0||size>data.Length-4||size==0&&fields!=1)throw new InvalidDataException();
            var text=Utf8.GetString(data.Slice(4,size));
            if(fields==0&&text!=slot[..8])throw new InvalidDataException();
            data=data[(4+size)..];
            fields++;
        }
        if(fields<3||fields>102)throw new InvalidDataException();
        return fields-2;
    }

    /// <summary>Проверяет, что каждый слот содержит одну завершённую версию и все блоки, перечисленные в манифесте.</summary>
    internal static void CheckContents(Dictionary<string,byte[]> files){
        if(files.Count is 0 or >MaxEntries)throw new InvalidDataException();
        foreach(var group in files.Keys.GroupBy(key=>key[..25])){
            var prefix=group.First()[..(group.First().LastIndexOf('/')+1)];
            if(!files.TryGetValue(prefix+"manifest",out var manifest))throw new InvalidDataException();
            int count=BlobCount(manifest,group.Key);
            bool withCount=files.TryGetValue(prefix+"blobs",out var stored);
            if(withCount&&(stored!.Length!=4||ReadInt32LittleEndian(stored)!=count))throw new InvalidDataException();
            // Exactly one committed version per slot. Never restore old or .new versions.
            if(group.Count()!=count+(withCount?2:1))throw new InvalidDataException();
            for(int i=0;i<count;i++)if(!files.ContainsKey(prefix+i))throw new InvalidDataException();
        }
    }

    // Only the simple, seekable ZIP written by the station. Bound the directory before
    // ZipArchive materializes its entries, including for forged counts and ZIP64 input.
    /// <summary>Проверяет границы центрального каталога ZIP перед чтением его записей.</summary>
    static int DirectoryOffset(ReadOnlySpan<byte> data){
        if(data.Length is <22 or >MaxArchiveBytes)throw new InvalidDataException();
        var end=data[^22..];
        int count=ReadUInt16LittleEndian(end[10..]);
        int size=ReadInt32LittleEndian(end[12..]),offset=ReadInt32LittleEndian(end[16..]);
        if(ReadUInt32LittleEndian(end)!=0x06054b50||ReadUInt32LittleEndian(end[4..])!=0||
           ReadUInt16LittleEndian(end[8..])!=count||ReadUInt16LittleEndian(end[20..])!=0||
           count is 0 or >MaxEntries||size<46*count||size>128*count||offset!=data.Length-22-size||offset<0)
            throw new InvalidDataException();
        return offset;
    }

    // Reject overlapping members, hidden payloads, local/central name mismatches,
    // descriptors and extra fields. Never extract paths via ZipFile.ExtractToDirectory.
    /// <summary>Сверяет локальный и центральный заголовки одной записи и продвигает оба смещения.</summary>
    static void CheckHeaders(ReadOnlySpan<byte> bytes,ref int local,ref int central,ZipArchiveEntry entry){
        var name=Encoding.ASCII.GetBytes(entry.FullName);
        var l=bytes[local..];
        var c=bytes[central..];
        if(l.Length<30+name.Length||c.Length<46+name.Length||
           ReadUInt32LittleEndian(l)!=0x04034b50||ReadUInt32LittleEndian(c)!=0x02014b50||
           ReadUInt32LittleEndian(c[42..])!=local||!c.Slice(6,24).SequenceEqual(l.Slice(4,24))||
           ReadUInt32LittleEndian(l[26..])!=name.Length||ReadUInt32LittleEndian(c[30..])!=0||
           ReadUInt16LittleEndian(c[34..])!=0||(ReadUInt16LittleEndian(l[6..])&~0x806)!=0||
           ReadUInt16LittleEndian(l[8..]) is not (0 or 8)||
           !l.Slice(30,name.Length).SequenceEqual(name)||!c.Slice(46,name.Length).SequenceEqual(name))
            throw new InvalidDataException();
        local=checked(local+30+name.Length+(int)entry.CompressedLength);
        central+=46+name.Length;
    }

    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(i=>{
        uint value=(uint)i;
        for(int bit=0;bit<8;bit++)value=(value>>1)^((value&1)==0?0:0xedb88320u);
        return value;
    }).ToArray();

    /// <summary>Разбирает архив в памяти с проверкой путей, размеров, CRC и структуры слотов.</summary>
    internal static Dictionary<string,byte[]> Read(byte[] bytes){
        try{
            int start=DirectoryOffset(bytes),central=start,local=0,budget=MaxExpandedBytes;
            using var zip=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
            if(zip.Entries.Count is 0 or >MaxEntries)throw new InvalidDataException();
            var files=new Dictionary<string,byte[]>(StringComparer.Ordinal);
            foreach(var entry in zip.Entries){
                if(entry.FullName.Split('/') is not [var slot,var version,var file]||
                   !Slot(slot)||VersionNumber(version)==0||entry.Length<=0||entry.Length>FileLimit(file)||
                   entry.Length>budget||entry.CompressedLength is <=0 or >MaxArchiveBytes||
                   ((FileAttributes)entry.ExternalAttributes&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=0||
                   ((entry.ExternalAttributes>>16)&0xf000) is not (0 or 0x8000))
                    throw new InvalidDataException();
                CheckHeaders(bytes,ref local,ref central,entry);
                if(local>start)throw new InvalidDataException();
                budget-=(int)entry.Length;
                var data=new byte[(int)entry.Length];
                using var input=entry.Open();
                input.ReadExactly(data);
                uint crc=uint.MaxValue;
                foreach(byte b in data)crc=(crc>>8)^CrcTable[(byte)(crc^b)];
                if(input.ReadByte()!=-1||~crc!=entry.Crc32||!files.TryAdd(entry.FullName,data))
                    throw new InvalidDataException();
            }
            if(local!=start||central!=bytes.Length-22)throw new InvalidDataException();
            CheckContents(files);
            return files;
        }catch(Exception e) when(e is IOException or ArgumentException or OverflowException or NotSupportedException){
            throw new InvalidDataException("Некорректный архив сохранений GTA 6.",e);
        }
    }

    /// <summary>Упаковывает проверенный набор файлов в ZIP и отклоняет архив сверх допустимого размера.</summary>
    internal static byte[] Pack(Dictionary<string,byte[]> files){
        CheckContents(files);
        using var buffer=new MemoryStream();
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true)){
            foreach(var (name,data) in files){
                using var stream=zip.CreateEntry(name,CompressionLevel.Fastest).Open();
                stream.Write(data);
            }
        }
        if(buffer.Length>MaxArchiveBytes)throw new InvalidDataException();
        return buffer.ToArray();
    }
}
