using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Metadata only. Nested depot/build data is not the installed AppState build.
internal static class GameManifestReader {
    static readonly Regex Tokens=new(@"\G\s*(?:""((?:\\.|[^""\\])*)""|([{}]))",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    internal static Dictionary<string,string>? SteamFields(string text){
        if(text.Length>256*1024)return null;
        text=text.TrimStart('\uFEFF');
        try{
            var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            int pos=0,depth=0;string? key=null;bool root=false,closed=false;
            while(pos<text.Length){
                if(string.IsNullOrWhiteSpace(text[pos..]))break;
                var m=Tokens.Match(text,pos);if(!m.Success||m.Index!=pos||closed)return null;
                pos+=m.Length;
                if(m.Groups[2].Success){
                    if(m.Groups[2].Value=="{"){
                        if(depth==0){if(!root||key!=null)return null;}
                        else if(depth==1){if(key==null||!fields.TryAdd(key,""))return null;key=null;}
                        if(++depth>32)return null;
                    }else{
                        if(depth==0||depth==1&&key!=null)return null;
                        if(--depth==0)closed=true;
                    }
                    continue;
                }
                var value=m.Groups[1].Value;
                if(depth==0){if(root||!value.Equals("AppState",StringComparison.OrdinalIgnoreCase))return null;root=true;}
                else if(depth==1){
                    if(key==null)key=value;
                    else{if(!fields.TryAdd(key,value))return null;key=null;}
                }
            }
            return closed&&depth==0?fields:null;
        }catch(RegexMatchTimeoutException){return null;}
    }
    internal static (string? Id,string? Build) SteamIdentity(Dictionary<string,string> fields,string fileName){
        var id=fields.GetValueOrDefault("appid");var build=fields.GetValueOrDefault("buildid");
        if(!GameManifestIdentity.Product("Steam",id)||!string.Equals(fileName,"appmanifest_"+id+".acf",StringComparison.OrdinalIgnoreCase))return (null,null);
        return (id,GameManifestIdentity.Build("Steam",build)?build:null);
    }
    internal static string? UniqueString(JsonElement root,string key){
        if(root.ValueKind!=JsonValueKind.Object)return null;
        string? value=null;int count=0;
        foreach(var p in root.EnumerateObject())if(p.NameEquals(key)){
            if(++count>1||p.Value.ValueKind!=JsonValueKind.String)return null;
            value=p.Value.GetString();
        }
        return count==1?value:null;
    }
    internal static (string? Id,string? Build) EpicIdentity(JsonElement root){
        var ns=UniqueString(root,"CatalogNamespace");var item=UniqueString(root,"CatalogItemId");var app=UniqueString(root,"AppName");
        if(!GameManifestIdentity.Token(ns,84)||!GameManifestIdentity.Token(item,84)||!GameManifestIdentity.Token(app,84))return (null,null);
        var id=ns+":"+item+":"+app;var build=UniqueString(root,"AppVersion");
        return (id,GameManifestIdentity.Build("Epic Games",build)?build:null);
    }
    internal static void SelfTest(){
        var fields=SteamFields("\"AppState\" { \"appid\" \"578080\" \"buildid\" \"123\" \"InstalledDepots\" { \"buildid\" \"999\" } }");
        if(fields==null||SteamIdentity(fields,"appmanifest_578080.acf")!=("578080","123")||SteamIdentity(fields,"appmanifest_999.acf")!=(null,null)||
           SteamFields("\"AppState\" { \"appid\" \"578080\" \"appid\" \"1\" }")!=null||
           SteamFields("\"AppState\" { \"appid\" \"578080\" ")!=null)
            throw new InvalidOperationException("Steam manifest identity fixture");
        using var epic=JsonDocument.Parse("""{"CatalogNamespace":"ns","CatalogItemId":"id","AppName":"Fortnite","AppVersion":"++Fortnite+Release-1.0"}""");
        using var duplicate=JsonDocument.Parse("""{"CatalogNamespace":"ns","CatalogItemId":"id","AppName":"Fortnite","AppName":"Other","AppVersion":"1"}""");
        if(EpicIdentity(epic.RootElement)!=("ns:id:Fortnite","++Fortnite+Release-1.0")||EpicIdentity(duplicate.RootElement)!=(null,null)||
           GameManifestIdentity.Valid(new("Folder","Local",ProductId:"123"))||GameManifestIdentity.Valid(new("Steam","Steam",BuildVersion:"123")))
            throw new InvalidOperationException("Epic manifest identity fixture");
        Console.WriteLine("PASS: direct manifest identity, nested build exclusion and malformed input");
    }
}
