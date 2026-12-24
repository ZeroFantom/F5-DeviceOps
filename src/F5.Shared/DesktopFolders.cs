namespace F5.Shared;

// Archive contents are never embedded in the dashboard, the grid or a result.
// Each chunk travels under the currently delivered job's station identity.
public sealed record DesktopArchiveChunk(string JobId,long Offset,byte[]? Data=null);
public sealed record DesktopFolderArchive(string Id,long Bytes,string Sha256,int FileCount,int Excluded,DesktopIcon[] Folders){
    public const int ChunkBytes=256*1024;
    public const long MaxBytes=1024L*1024*1024;
    public const int MaxEntries=10000;
    public static bool FolderName(string? name)=>DesktopContentRules.Segment(name)&&!DesktopLayout.Shortcut(name)&&
        name==name!.Trim()&&!name.StartsWith('$')&&!name.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    public bool Valid(DesktopGrid grid)=>Guid.TryParseExact(Id,"N",out _)&&Bytes is >0 and <=MaxBytes&&
        Sha256 is {Length:64}&&Sha256.All(Uri.IsHexDigit)&&FileCount is >=0 and <=MaxEntries&&Excluded is >=0 and <=MaxEntries&&
        Folders is {Length:<=500}&&Folders.All(f=>f!=null&&FolderName(f.Key)&&!f.Customized&&f.OriginalTarget==null&&f.OriginalIconPng==null)&&
        DesktopLayout.Valid(grid with{Icons=[..grid.Icons,..Folders]});
    public DesktopFolderArchive Edit(DesktopGrid grid,DesktopIcon[]? updates){
        if(updates==null)return this;
        var changed=this with{Folders=updates};
        if(!changed.Valid(grid)||!Folders.Select(f=>f.Key).ToHashSet(StringComparer.Ordinal).SetEquals(updates.Select(f=>f.Key))||
            grid.Icons.Concat(updates).Select(i=>(i.X,i.Y)).Distinct().Count()!=grid.Icons.Length+updates.Length)
            throw new InvalidDataException("Проверьте имена и позиции папок в эталоне.");
        return changed;
    }
}
