using F5.Shared;

sealed class UpdaterSelfRelease {
    readonly string root;
    internal UpdaterSelfRelease(string dataDir)=>root=Path.Combine(dataDir,"updater-self-releases");
    // This directory is distinct from SSH transition kits: publishing an SSH kit
    // must not implicitly enable self-update distribution.
    internal static long Limit(string? name)=>name switch{
        "transition.json"=>16384,"transition.sig"=>1024,"transition.zip"=>UpdaterTransitionKit.MaxArchive,_=>0
    };
    internal Stream? Open(string version,string name){
        var limit=Limit(name);
        if(limit==0||version!=ReleaseVersion.Current||!ReleaseVersion.UpdateCompatible(version))return null;
        FileStream? stream=null;
        try{
            var path=Path.Combine(root,version,name);
            for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return null;
            stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length<1||stream.Length>limit)return null;
            var result=stream;stream=null;return result;
        }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}finally{stream?.Dispose();}
    }
    internal bool Ready(string version,string publicKey){
        try{
            using var manifest=Open(version,"transition.json");using var signature=Open(version,"transition.sig");using var archive=Open(version,"transition.zip");
            if(manifest==null||signature==null||archive==null)return false;
            byte[] Bytes(Stream s){using var copy=new MemoryStream();s.CopyTo(copy);return copy.ToArray();}
            var m=UpdaterTransitionKit.VerifyManifest(Bytes(manifest),Bytes(signature),publicKey,version);
            return archive.Length==m.Size; // Full digest verified by the receiving Updater.
        }catch(Exception e) when(e is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or ArgumentException){return false;}
    }
    internal static void SelfTest(){
        if(Limit("../transition.zip")!=0||Limit("bundle.zip")!=0||Limit("transition.json")!=16384||Limit("transition.zip")!=UpdaterTransitionKit.MaxArchive)
            throw new InvalidOperationException("Self-release filename or size contract");
    }
}
