using F5.Shared;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class DownloadFeeds
{
    const string Root="https://raw.githubusercontent.com/";
    static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=512*1024
    };
    internal static async Task<string[]> Load(string game,CancellationToken ct)
    {
        var path=game switch{
            "cs2"=>"tplevaka/MYTHIC-CHECKER/main/electron/backend/data/signatures.json",
            "dota2"=>"ifny75/ScumCheckerV2/main/scanner/FileScanner.cpp",
            _=>throw new InvalidDataException()
        };
        var bytes=await Client.GetByteArrayAsync(Root+path,ct);
        return Parse(game,new UTF8Encoding(false,true).GetString(bytes));
    }

    internal static string[] Parse(string game,string text)
    {
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        void Add(string value){
            if(DownloadName.Create(game,value) is not {} item)return;
            var key=DownloadName.Compact(item.Name);
            if(key.Length<5||key is "umbrella" or "gamesense" or "anticheat" or "explorer" or "discord" or
                "browser" or "chrome" or "system" or "injector" or "processhacker" or "systeminformer")return;
            names.TryAdd(key,item.Name);
        }
        if(game=="cs2"){
            using var json=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=12});
            var rows=json.RootElement.GetProperty("cheats");
            if(rows.GetArrayLength() is <5 or >500)throw new InvalidDataException();
            foreach(var row in rows.EnumerateArray()){
                if(row.GetProperty("risk").GetString()!="high")continue;
                if(DownloadName.Create(game,row.GetProperty("cheat").GetString()) is not {} brand)continue;
                var key=DownloadName.Compact(brand.Name);
                // Require a related Windows filename. For ambiguous brands only keep specific variants.
                foreach(var file in row.GetProperty("files").EnumerateArray()){
                    var value=file.GetString();
                    if(value==null||Path.GetExtension(value).ToLowerInvariant() is not (".exe" or ".dll")||
                        DownloadName.Create(game,value) is not {} alias)continue;
                    var token=DownloadName.Compact(alias.Name);
                    if(!token.StartsWith(key,StringComparison.Ordinal))continue;
                    if(key is "midnight" or "fatality" or "pandora" or "synthetic" or "primordial" or
                        "evolution" or "onetap" or "luckycharms" or "pandorasbox" or "xone"){
                        if(token==key+"loader"||token==key+"launcher"||token==key+"auth")Add(alias.Name);
                    }else Add(brand.Name);
                }
            }
            if(names.Count<5||!names.ContainsKey("neverlose")||!names.ContainsKey("aimware"))throw new InvalidDataException();
        }else if(game=="dota2"){
            // This upstream has no JSON for Dota. Read only the literal group at the end of
            // ContainsCriticalToken, excluding drivers, developer tools and other games.
            var group=DotaGroup().Match(text);
            if(!group.Success)throw new InvalidDataException();
            foreach(Capture token in group.Groups["name"].Captures)Add(token.Value);
            if(!names.ContainsKey("melonity")||!names.ContainsKey("ambrela")||!names.ContainsKey("ambrella"))
                throw new InvalidDataException();
        }else throw new InvalidDataException();
        if(names.Count>DownloadName.FeedLimit)throw new InvalidDataException();
        return names.Values.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [GeneratedRegex(@"bool ContainsCriticalToken\([^{}]*\)\s*\{\s*static const std::vector<std::wstring> critical\s*=\s*\{[^{}]*?L""hwid""\s*,\s*(?:L""(?<name>[a-zA-Z0-9._ -]{4,64})""\s*,\s*)+L""scumhack""\s*,?\s*\}\s*;",RegexOptions.CultureInvariant,500)]
    private static partial Regex DotaGroup();
}
