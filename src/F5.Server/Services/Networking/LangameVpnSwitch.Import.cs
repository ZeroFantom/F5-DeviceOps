using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed partial class LangameVpnSwitch {
    // Only the known static BAT wrapper format is supported. Never execute, unpack
    // through a process, persist an upload, or accept an endpoint from an executable.
    internal const int MaxImportBytes=256*1024;
    const int PayloadOffset=77894,TrailerLength=37;
    const int MaxTargets=100;
    static readonly byte[] WrapperKey=Encoding.ASCII.GetBytes("SativaSmok");
    static readonly Regex NamePattern=new(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,31}\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex EntryPattern=new(@"\Aset PC\[([1-9][0-9]{0,2})\]=([A-Za-z0-9][A-Za-z0-9_-]{0,31})\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking|RegexOptions.IgnoreCase);
    static readonly Regex PlayerPattern=new(@"\A(?:PC([0-9]{2,3})|F([0-9]{2,3})[A-Za-z]{2,8})\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking|RegexOptions.IgnoreCase);
    internal sealed record SwitcherTarget(int Index,string Name);
    internal sealed record SwitcherProfile(string Token,SwitcherTarget[] Targets,string MediaField,bool Imported){public override string ToString()=>"LANGame VPN profile";}
    internal sealed record SettingsView(bool Configured,bool CanChange,string[] Targets,string[] GuestTargets,bool Imported,string? MediaField);
    static bool MediaAllowed(string? field)=>field is "mediaIds" or "SEMiaIds";
    static string CurlLine(string mediaField)=>
        "curl -s -X POST \"%msgtpUrl%\" -H \"Authorization: Bearer %msgtpToken%\" -H \"Content-Type: application/json\" -d \"{\\\"text\\\":\\\"VPN!PC[%choice%]!\\\",\\\""+mediaField+"\\\":[\\\"\\\"]}\"";
    static SwitcherProfile? Legacy(string? token)=>!ValidToken(token)?null:new(token!,
        Enumerable.Range(1,50).Select(i=>new SwitcherTarget(i,$"PC{i:00}")).Append(new(51,"ADMINPC")).ToArray(),"mediaIds",false);
    static bool ValidProfile(SwitcherProfile? p)=>p!=null&&ValidToken(p.Token)&&MediaAllowed(p.MediaField)&&p.Targets is {Length:>=1 and <=MaxTargets}&&
        p.Targets.All(t=>t!=null&&t.Name!=null&&NamePattern.IsMatch(t.Name))&&
        p.Targets.Select(t=>t.Index).SequenceEqual(Enumerable.Range(1,p.Targets.Length))&&
        p.Targets.Select(t=>t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==p.Targets.Length;
    static bool GuestTarget(SwitcherTarget target){
        var m=PlayerPattern.Match(target.Name);
        return m.Success&&!target.Name.Contains("ADMIN",StringComparison.OrdinalIgnoreCase)&&!target.Name.Contains("SERVER",StringComparison.OrdinalIgnoreCase)&&int.TryParse(m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value,out var n)&&n==target.Index;
    }
    static SwitcherTarget? Match(SwitcherProfile profile,string? name)=>profile.Targets.FirstOrDefault(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
    SettingsView ViewOf(SwitcherProfile? profile,bool canChange)=>new(profile!=null,canChange,
        profile?.Targets.Select(t=>t.Name).ToArray()??[],profile?.Targets.Where(GuestTarget).Select(t=>t.Name).ToArray()??[],profile?.Imported==true,profile?.MediaField);
    internal SettingsView Status(bool canChange)=>ViewOf(readProfile(),canChange);
    static bool SameProfile(SwitcherProfile? a,SwitcherProfile b)=>a!=null&&a.Token==b.Token&&a.Imported==b.Imported&&a.MediaField==b.MediaField&&a.Targets.SequenceEqual(b.Targets);

    internal static SwitcherProfile? ParseSwitcher(byte[] exe){
        if(exe.Length<=PayloadOffset+TrailerLength||exe.Length>MaxImportBytes||exe[0]!=(byte)'M'||exe[1]!=(byte)'Z')return null;
        int pe=BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(60,4));
        if(pe<64||pe>PayloadOffset-6||!exe.AsSpan(pe,4).SequenceEqual(new byte[]{80,69,0,0})||BinaryPrimitives.ReadUInt16LittleEndian(exe.AsSpan(pe+4,2))!=0x14c)return null;
        var plain=new byte[exe.Length-PayloadOffset-TrailerLength];
        try{
            for(int i=0;i<plain.Length;i++){
                var k=i%WrapperKey.Length;
                var b=(byte)(exe[PayloadOffset+i]-WrapperKey[k]-WrapperKey[(k+1)%WrapperKey.Length]);
                if((b is not (9 or 10 or 13)&&b<32)||b>126)return null;
                plain[i]=b;
            }
            var lines=Encoding.ASCII.GetString(plain).Split('\n').Select(l=>l.Trim()).Where(l=>l.Length>0).ToArray();
            if(lines.Length<8||!lines[0].Equals("@echo off",StringComparison.OrdinalIgnoreCase))return null;
            string[] Values(string prefix)=>lines.Where(l=>l.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).Select(l=>l[prefix.Length..]).ToArray();
            var urls=Values("set msgtpUrl=");var tokens=Values("set msgtpToken=");
            if(urls.Length!=1||urls[0]!=Destination.AbsoluteUri||tokens.Length!=1||!ValidToken(tokens[0]))return null;
            var curl=lines.Where(l=>l.StartsWith("curl ",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(curl.Length!=1)return null;
            var media=new[]{"mediaIds","SEMiaIds"}.SingleOrDefault(f=>curl[0]==CurlLine(f));
            if(media==null)return null;
            var targets=new List<SwitcherTarget>();
            foreach(var line in lines.Where(l=>l.StartsWith("set PC[",StringComparison.OrdinalIgnoreCase))){
                var m=EntryPattern.Match(line);
                if(!m.Success||!int.TryParse(m.Groups[1].Value,out int index)||targets.Count>=MaxTargets)return null;
                targets.Add(new(index,m.Groups[2].Value));
            }
            var profile=new SwitcherProfile(tokens[0],targets.OrderBy(t=>t.Index).ToArray(),media,true);
            return ValidProfile(profile)?profile:null;
        }finally{CryptographicOperations.ZeroMemory(plain);}
    }
    internal async Task<IResult> Import(byte[] exe,bool confirm,string? expectedHash,Store store,CancellationToken cancel){
        var profile=ParseSwitcher(exe);
        if(profile==null)return Results.BadRequest(new{error="Формат переключателя не поддерживается или его параметры небезопасны. Используйте ручную настройку."});
        var hash=Convert.ToHexString(SHA256.HashData(exe));
        var stations=store.Views();
        var matched=stations.Count(p=>Match(profile,p.Name)!=null&&stations.Count(x=>string.Equals(x.Name,p.Name,StringComparison.OrdinalIgnoreCase))==1);
        if(!confirm)return Results.Ok(new{sha256=hash,targets=profile.Targets.Select(t=>t.Name),guestTargets=profile.Targets.Where(GuestTarget).Select(t=>t.Name),mediaField=profile.MediaField,matched,registered=stations.Length});
        if(!string.Equals(hash,expectedHash,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Файл изменился после предпросмотра. Выберите его заново."});
        if(stations.Length>0&&matched==0)return Results.Conflict(new{error="Ни одно имя из переключателя не совпало с зарегистрированными ПК. Проверьте принадлежность файла клубу."});
        if(writeProfile==null)return Results.StatusCode(500);
        if(!await batchGate.WaitAsync(0,cancel))return Results.Conflict(new{error="Дождитесь окончания отправки VPN-команды."});
        try{
            writeProfile(profile);
            if(!SameProfile(readProfile(),profile))return Results.StatusCode(500);
            return Results.Ok(Status(true));
        }catch(Exception){return Results.StatusCode(500);}
        finally{batchGate.Release();}
    }
}
