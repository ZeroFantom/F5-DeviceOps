using System.Text;
using System.Text.Json.Serialization;

namespace F5.Shared;

// Server-assigned literals only. Never interpret patterns supplied by a feed or an operator.
public sealed record DownloadName(string Game,string Name)
{
    public const int ManualLimit=200,FeedLimit=200;
    [JsonIgnore] public string Code=>"list:"+Game+":"+Name;
    public static string Compact(string value)=>new(value.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static DownloadName? Create(string? game,string? input)
    {
        if(game is not ("cs2" or "dota2")||input is not {Length:>0 and <=72})return null;
        var name=input.Trim().Normalize(NormalizationForm.FormKC);
        if(name.Contains('/')||name.Contains('\\')||name.Contains(':'))return null;
        if(DownloadRules.AllowedExtension(Path.GetExtension(name).ToLowerInvariant()))
            name=Path.GetFileNameWithoutExtension(name).Trim();
        if(DownloadRules.AllowedExtension(Path.GetExtension(name).ToLowerInvariant())||
            name.Length is 0 or >64||!char.IsLetterOrDigit(name[0])||!char.IsLetterOrDigit(name[^1])||
            name.Any(c=>!char.IsLetterOrDigit(c)&&c is not (' ' or '.' or '-' or '_')))return null;
        var key=Compact(name);
        if(key.Length<4||!key.Any(char.IsLetter)||key is "loader" or "installer" or "install" or "setup" or
            "update" or "updater" or "launcher" or "client" or "windows" or "steam" or "dota" or "dota2")return null;
        return new(game,name);
    }

    // Only decode previously accepted codes from the server database. Removed rules retain their labels.
    public static (string Game,string Reason)? StoredLabel(string code)=>
        code.Split(':',3) is ["list",var game,var name] && Create(game,name) is {} item && item.Code==code
            ? (game=="cs2"?"CS2":"Dota 2",name) : null;
}

public sealed class DownloadNameIndex
{
    readonly (string Key,string Code)[] entries;
    public DownloadNameIndex(DownloadName[] names)
    {
        if(names.Length>DownloadName.ManualLimit+2*DownloadName.FeedLimit||
            names.Any(n=>n==null||DownloadName.Create(n.Game,n.Name)!=n))throw new InvalidDataException();
        entries=names.Select(n=>(Key:DownloadName.Compact(n.Name),n.Code)).OrderByDescending(x=>x.Key.Length).ToArray();
    }
    public string? Find(string compact)
    {
        foreach(var entry in entries)if(compact.Contains(entry.Key,StringComparison.Ordinal))return entry.Code;
        return null;
    }
}
