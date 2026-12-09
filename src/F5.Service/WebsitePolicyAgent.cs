using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;
static class WebsitePolicyAgent {
    static readonly string[] Paths=[@"SOFTWARE\Policies\Google\Chrome\URLBlocklist",@"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist"];
    static readonly string FilePath=Path.Combine(Operations.Root,"website-policy-owned.json");
    static string[] Read(RegistryKey root,string path){
        using var k=root.OpenSubKey(path);if(k==null)return [];
        var names=k.GetValueNames();
        if(names.Length>200)throw new InvalidDataException("Существующая политика браузера");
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
    internal static WebsitePolicyReport Apply(WebsitePolicy policy){
        try{
            if(policy.Revision<0||policy.Domains is not {Length:<=200}||!policy.Domains.All(WebsiteDomains.Valid)||policy.Domains.Distinct().Count()!=policy.Domains.Length)return new(policy.Revision,"failed");
            if(!OperatingSystem.IsWindows())return new(policy.Revision,"failed");
            var owned=File.Exists(FilePath)?JsonSerializer.Deserialize<string[]>(File.ReadAllText(FilePath))??throw new InvalidDataException("Файл владения повреждён"):Array.Empty<string>();
            if(owned.Length>200||!owned.All(WebsiteDomains.Valid))return new(policy.Revision,"conflict");
            using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            // Do not touch pre-existing third-party URLBlocklist. Only replace exact F5-owned values.
            if(Paths.Any(path=>!Read(root,path).SequenceEqual(owned)))return new(policy.Revision,"conflict");
            var filters=policy.Domains.Select(WebsiteDomains.BrowserFilter).ToArray();
            if(owned.SequenceEqual(filters))return new(policy.Revision,"applied");
            var changed=new List<string>();
            try{
                foreach(var path in Paths){changed.Add(path);Write(root,path,owned,filters);}
                InstallerProtocol.Write(FilePath,filters);
                return new(policy.Revision,"applied");
            }catch{
                foreach(var path in changed.AsEnumerable().Reverse())try{if(Read(root,path).SequenceEqual(filters))Write(root,path,filters,owned);}catch{}
                return new(policy.Revision,"failed");
            }
        }catch(InvalidDataException){return new(policy.Revision,"conflict");}catch{return new(policy.Revision,"failed");}
    }
}
