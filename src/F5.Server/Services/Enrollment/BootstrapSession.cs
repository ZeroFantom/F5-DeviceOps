using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;
using Microsoft.AspNetCore.DataProtection;

// One short-lived invitation, its idempotent retries and outstanding authenticated
// kit downloads. This is separate from the station database and from server backups.
internal sealed partial class BootstrapBundles {
    internal const string SessionName=".bootstrap-session.bin";
    const int MaxDownloads=4096;
    SessionFile? sessionFile;
    sealed record SavedSession(string Version,string Origin,string? Pin,string Hash,Ticket Ticket,
        Dictionary<string,KitAccess> Downloads);

    sealed class SessionFile {
        const int MaxBytes=4*1024*1024;
        readonly string file;
        readonly ITimeLimitedDataProtector protector;
        internal SessionFile(string directory,IDataProtectionProvider provider){
            var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            file=Path.Combine(root,SessionName);
            protector=provider.CreateProtector("F5.Bootstrap.Session.v1",root.ToUpperInvariant()).ToTimeLimitedDataProtector();
        }
        internal SavedSession? Read(){
            if(!File.Exists(file))return null;
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Linked bootstrap session file");
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length is <1 or >MaxBytes)throw new InvalidDataException("Invalid bootstrap session size");
            var bytes=new byte[input.Length];input.ReadExactly(bytes);
            var unprotected=protector.Unprotect(bytes,out _);
            try{return JsonSerializer.Deserialize<SavedSession>(unprotected,Json);}
            finally{CryptographicOperations.ZeroMemory(unprotected);}
        }
        internal void Save(SavedSession data){
            var raw=JsonSerializer.SerializeToUtf8Bytes(data,Json);
            byte[] encrypted;
            try{encrypted=protector.Protect(raw,data.Ticket.Expires);}
            finally{CryptographicOperations.ZeroMemory(raw);}
            if(encrypted.Length>MaxBytes)throw new IOException("Bootstrap session exceeds limit");
            var tmp=file+".tmp";
            File.Delete(tmp);
            try{
                using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    output.Write(encrypted);output.Flush(true);
                }
                File.Move(tmp,file,true);
            }finally{File.Delete(tmp);}
        }
        internal void Clear(){File.Delete(file);}
    }

    // Enabled by installed hosts, or by an explicit temporary provider in tests.
    internal void EnablePersistence(string directory,IDataProtectionProvider provider){
        if(origin==null)return;
        sessionFile=new(directory,provider);
        try{
            var saved=sessionFile.Read();
            if(saved==null)return;
            var now=DateTimeOffset.UtcNow;
            if(saved.Version!=ReleaseVersion.Current||saved.Origin!=origin.AbsoluteUri||saved.Pin!=tlsPin||
               !Secret(saved.Hash)||saved.Ticket is not {Stations:not null} ticket||ticket.Club!=Club()||
               ticket.Expires<=now||ticket.Expires>now.AddHours(24)||ticket.Stations.Count>Limit||
               saved.Downloads==null||saved.Downloads.Count>MaxDownloads)return;
            // System.Text.Json does not preserve the case-insensitive machine-name comparer.
            var stations=new Dictionary<string,Registration>(ticket.Stations,StringComparer.OrdinalIgnoreCase);
            tickets.Add(saved.Hash,ticket with{Stations=stations});
            foreach(var pair in saved.Downloads)
                if(pair.Value.Expires>now&&pair.Value.Expires<=ticket.Expires)downloads.Add(pair.Key,pair.Value);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or
            CryptographicException or JsonException or ArgumentException){
            tickets.Clear();downloads.Clear();
            // The protector can reject expired grants or a key ring from another OS account.
            // Neither case should stop F5 Server or disclose a token in the startup log.
            Console.Error.WriteLine("F5 bootstrap session unavailable. Issue a new invitation.");
        }
    }

    void SaveSession(string hash,Ticket ticket){
        if(sessionFile==null||origin==null)return;
        sessionFile.Save(new(ReleaseVersion.Current,origin.AbsoluteUri,tlsPin,hash,ticket,downloads));
    }
}
