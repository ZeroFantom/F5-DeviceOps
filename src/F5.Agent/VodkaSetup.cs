using System.Diagnostics;
using System.Management;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

namespace F5.AgentInternal;

// Fetch only metadata from VODKA's own release source. All executable downloads,
// checksum verification, staging, rollback and restart belong to the launcher.
internal static partial class VodkaSetup {
    const string Feed="https://git.gtahub.st/api/v1/repos/skuza/vodka/releases/latest";
    const string Releases="https://git.gtahub.st/skuza/vodka/releases";
    const string Components="vodka-components", Unknown="vodka-version";
    static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=256*1024
    };

    static bool Stable(string version)=>version.Length is >4 and <=20&&
        Version.TryParse(version,out var number)&&number.Build>=0&&number.Revision==-1&&number.ToString()==version;
    static string Latest(JsonElement release){
        var tag=release.GetProperty("tag_name").GetString();
        if(tag is not ['v',..]||!Stable(tag[1..])||release.GetProperty("draft").GetBoolean()||
            release.GetProperty("prerelease").GetBoolean()||release.GetProperty("html_url").GetString()!=$"{Releases}/tag/{tag}")
            throw new InvalidDataException();
        foreach(var file in new[]{"vodka-win64.zip","SHA256SUMS.txt"}){
            var asset=release.GetProperty("assets").EnumerateArray().Single(a=>
                string.Equals(a.GetProperty("name").GetString(),file,StringComparison.OrdinalIgnoreCase));
            if(asset.GetProperty("browser_download_url").GetString()!=$"{Releases}/download/{tag}/{file}"||
                asset.GetProperty("size").GetInt64()<=0)throw new InvalidDataException();
        }
        return tag[1..];
    }

    static bool NeedsUpdate(Version installed,bool prerelease,string latest){
        var target=Version.Parse(latest);
        return target>installed||target==installed&&prerelease;
    }

    // Only classify unambiguous GeForce models. A workstation called "RTX
    // 5000" does not necessarily have Blackwell hardware.
    static int Family(string? gpu){
        var match=Regex.Match(gpu??"",@"\bGeForce\s+RTX\s+([2-5])0[0-9]{2}(?:\b|Ti\b)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return match.Success?match.Groups[1].Value[0]-'0':0;
    }
    static int Detect(){
        if(!OperatingSystem.IsWindows())return 0;
        try{
            using var query=new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"),
                new ObjectQuery("SELECT Name FROM Win32_VideoController"),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(3),Rewindable=false});
            using var rows=query.Get();
            int family=0;
            foreach(ManagementObject row in rows)using(row)family=Math.Max(family,Family(row["Name"] as string));
            return family;
        }catch(Exception e) when(e is not OutOfMemoryException){return 0;}
    }
    static readonly Lazy<int> Gpu=new(Detect);
    internal static bool Int8Gpu()=>Gpu.Value is 2 or 3;

    // Windows package names and files from launcher/src-tauri/src/runtimes.rs.
    // Automatic runtimes covers selected DLSS, RR and Streamline. Frame Warp
    // and signed Neural Rendering are separate, optional package rows.
    static IEnumerable<string> Missing(string root,int family,bool optional){
        if(family==0)yield break;
        bool Has(string folder,string file)=>File.Exists(Path.Combine(root,folder,file));
        if(!Has("dlss","nvngx_dlss.dll"))yield return "NVIDIA DLSS";
        if(!Has("dlss","nvngx_dlssd.dll"))yield return "NVIDIA DLSS Ray Reconstruction";
        if(new[]{"sl.interposer.dll","sl.common.dll","sl.dlss_g.dll","sl.reflex.dll","sl.pcl.dll","nvngx_dlssg.dll"}
            .Any(name=>!Has("streamline",name)))yield return "NVIDIA Streamline";
        if(!optional)yield break;
        if(!Has("dlss","nvngx_latewarp.dll"))yield return "NVIDIA Reflex 2 Frame Warp";
        if(family==5&&!Has("dlss","nvngx_dlssnr.dll"))yield return "DLSS 5 Neural Rendering";
        if(family is 2 or 3&&!Has("dlss-int8","dlssg_sm86.dll"))yield return "DLSS INT8 Accelerator";
    }

    internal static async Task<string?> Check(LocalGameFiles.Installation app,string kind,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        try{
            var info=FileVersionInfo.GetVersionInfo(app.Launcher);
            var installed=new Version(info.ProductMajorPart,info.ProductMinorPart,info.ProductBuildPart);
            if(installed==new Version(0,0,0))throw new InvalidDataException();
            using var release=JsonDocument.Parse(await Client.GetByteArrayAsync(Feed,ct).ConfigureAwait(false));
            var latest=Latest(release.RootElement);
            if(NeedsUpdate(installed,info.IsPreRelease||info.ProductVersion?.Contains('-')==true,latest))return latest;
            if(app.Game!=null&&Missing(Path.GetDirectoryName(app.Engine)!,Gpu.Value,kind==DesktopApps.Vodka).Any())
                return Components;
            return null;
        }catch(Exception e) when(e is not OutOfMemoryException){
            ct.ThrowIfCancellationRequested();
            // The club's previously approved offline build remains playable.
            return kind==DesktopApps.Vodka?Unknown:null;
        }
    }

    internal static bool ValidPlan(string plan)=>plan==Components||Stable(plan);
    internal static async Task<string> Finish(Process child,string plan,Func<bool> allowed,CancellationToken ct){
        if(plan==Unknown)return Unknown;
        if(child.HasExited)return "game-exited";
        try{
            if(allowed()&&ValidPlan(plan)&&await GuestUiaIsolation.ConfigureVodka(child,plan,allowed,ct)&&plan!=Components)
                return "vodka-updating";
        }catch(Exception e) when(e is not OutOfMemoryException){
            ct.ThrowIfCancellationRequested();
        }
        // Never repeat an unconfirmed invocation, launch the game, or update
        // either approval here. The next request verifies the files afresh.
        return plan==Components?Components:"vodka-update";
    }
}
