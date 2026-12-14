using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;
static class WebsitePolicyAgent {
    static readonly string[] Paths=[@"SOFTWARE\Policies\Google\Chrome\URLBlocklist",@"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist"];
    static readonly string FilePath=Path.Combine(Operations.Root,"website-policy-owned.json");
    static string[] Read(RegistryKey root,string path){
        using var k=root.OpenSubKey(path);if(k==null)return [];
        var names=k.GetValueNames();
        if(names.Length>WebsiteDomains.Limit)throw new InvalidDataException("Существующая политика браузера");
        var list=new List<string>();
        for(int i=1;i<=names.Length;i++){var n=i.ToString(System.Globalization.CultureInfo.InvariantCulture);if(!names.Contains(n)||k.GetValueKind(n)!=RegistryValueKind.String||k.GetValue(n) is not string v||!WebsiteDomains.Valid(v))throw new InvalidDataException("Существующая политика браузера");list.Add(v);}
        return list.ToArray();
    }
    static void Write(RegistryKey root,string path,string[] from,string[] to){
        if(!Read(root,path).SequenceEqual(from))throw new InvalidDataException("Политика изменена извне");
        if(from.SequenceEqual(to))return;
        using var k=root.CreateSubKey(path,true);
        for(int i=0;i<to.Length;i++)k.SetValue((i+1).ToString(System.Globalization.CultureInfo.InvariantCulture),to[i],RegistryValueKind.String);
        for(int i=to.Length;i<from.Length;i++)k.DeleteValue((i+1).ToString(System.Globalization.CultureInfo.InvariantCulture),false);
        k.Flush();if(!Read(root,path).SequenceEqual(to))throw new IOException("Политика не подтверждена");
    }
    internal static void SelfTest(){
        if(!OperatingSystem.IsWindows())return;
        using var root=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry64);
        var path=@"Software\F5DeviceOpsTests\WebsitePolicy-"+Guid.NewGuid().ToString("N");
        try{Write(root,path,[],["example.org"]);if(!Read(root,path).SequenceEqual(new[]{"example.org"}))throw new InvalidOperationException("Website policy write");
            bool refused=false;try{Write(root,path,[],["example.net"]);}catch(InvalidDataException){refused=true;}if(!refused)throw new InvalidOperationException("Website conflict not refused");
            Write(root,path,["example.org"],[]);if(Read(root,path).Length!=0)throw new InvalidOperationException("Website policy removal");
        }finally{root.DeleteSubKeyTree(path,false);}
    }
    internal static bool AllowsMedia(string kind){
        var domains=kind==DesktopApps.Discord?new[]{"discord.com","discord.gg","discordapp.com","discordapp.net","discord.media","discordcdn.com"}:
            new[]{"youtube.com","youtu.be","googlevideo.com","ytimg.com","youtube-nocookie.com","youtubei.googleapis.com"};
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        return !Paths.SelectMany(path=>Read(root,path)).Any(rule=>domains.Any(domain=>domain.Equals(rule,StringComparison.OrdinalIgnoreCase)||
            domain.EndsWith("."+rule,StringComparison.OrdinalIgnoreCase)||rule.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase)));
    }
    internal static WebsitePolicyReport Apply(WebsitePolicy policy){
        WebsitePolicyReport Result(string state,string? reason=null,string? browser=null)=>new(policy.Revision,state,reason,browser,DateTimeOffset.UtcNow);
        string? Browser(string path)=>path==Paths[0]?"chrome":path==Paths[1]?"edge":null;
        try{
            if(policy.Revision<0||policy.Domains is not {Length:<=WebsiteDomains.Limit}||!policy.Domains.All(WebsiteDomains.Valid)||policy.Domains.Distinct().Count()!=policy.Domains.Length)return Result("failed","invalid-policy");
            if(!OperatingSystem.IsWindows())return Result("failed","unsupported");
            string[] owned;
            try{owned=File.Exists(FilePath)?JsonSerializer.Deserialize<string[]>(File.ReadAllText(FilePath))??throw new InvalidDataException("Файл владения повреждён"):Array.Empty<string>();}
            catch(JsonException){return Result("conflict","ownership-invalid");}
            catch(InvalidDataException){return Result("conflict","ownership-invalid");}
            if(owned.Length>WebsiteDomains.Limit||!owned.All(WebsiteDomains.Valid))return Result("conflict","ownership-invalid");
            using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            // Do not touch pre-existing third-party URLBlocklist. Only replace exact F5-owned values.
            foreach(var path in Paths){
                try{if(!Read(root,path).SequenceEqual(owned))return Result("conflict","external-policy",Browser(path));}
                catch(InvalidDataException){return Result("conflict","external-policy",Browser(path));}
                catch(UnauthorizedAccessException){return Result("failed","access-denied",Browser(path));}
                catch(System.Security.SecurityException){return Result("failed","access-denied",Browser(path));}
            }
            var filters=policy.Domains.Select(WebsiteDomains.BrowserFilter).ToArray();
            if(owned.SequenceEqual(filters))return Result("applied","verified");
            var changed=new List<string>();string? writing=null;
            try{
                foreach(var path in Paths){writing=path;changed.Add(path);Write(root,path,owned,filters);}
                writing=null;InstallerProtocol.Write(FilePath,filters);
                return Result("applied","verified");
            }catch(Exception e){
                foreach(var path in changed.AsEnumerable().Reverse())try{if(Read(root,path).SequenceEqual(filters))Write(root,path,filters,owned);}catch{}
                // If rollback cannot be verified, expose that fact instead of claiming restoration.
                var restored=false;
                try{restored=Paths.All(path=>Read(root,path).SequenceEqual(owned));}catch{}
                return Result("failed",!restored?"rollback-unverified":e is UnauthorizedAccessException or System.Security.SecurityException?"access-denied":writing==null?"ownership-write":"registry-write",writing==null?null:Browser(writing));
            }
        }catch(UnauthorizedAccessException){return Result("failed","access-denied");}
        catch(System.Security.SecurityException){return Result("failed","access-denied");}
        catch(InvalidDataException){return Result("conflict","ownership-invalid");}
        catch{return Result("failed","unexpected");}
    }
}
