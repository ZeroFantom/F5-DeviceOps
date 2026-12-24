using System.Globalization;
using System.Runtime.InteropServices;

/// <summary>Консервативный допуск к генерации по доступной памяти хоста. Не измеряет VRAM или память модели.</summary>
internal static class LocalAiMemory {
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus {
        public uint Length,Load;
        public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,AvailableExtended;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus value);
    internal sealed record Snapshot(string State,long? AvailableMiB,int OutputTokens);
    internal static Snapshot Classify(long? free)=>free switch{
        null or <0=>new("unknown",null,0),
        <4096=>new("low-memory",free,0),
        <8192=>new("economy",free,256),
        _=>new("standard",free,512)
    };
    internal static long? LinuxAvailable(IEnumerable<string> lines){
        foreach(var line in lines){
            if(!line.StartsWith("MemAvailable:",StringComparison.Ordinal))continue;
            var parts=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            return parts.Length==3&&parts[2]=="kB"&&long.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var kb)&&kb>=0?kb/1024:null;
        }
        return null;
    }
    internal static Snapshot Read(){
        try{
            if(OperatingSystem.IsWindows()){
                var m=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};
                return Classify(GlobalMemoryStatusEx(ref m)?(long)(m.Available/1048576):null);
            }
            if(OperatingSystem.IsLinux())return Classify(LinuxAvailable(File.ReadLines("/proc/meminfo").Take(128)));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException){}
        return Classify(null);
    }
    internal static void SelfTest(){
        if(Classify(null).OutputTokens!=0||Classify(-1).State!="unknown"||Classify(4095).OutputTokens!=0||
            Classify(4096)!=new Snapshot("economy",4096,256)||Classify(8191).OutputTokens!=256||Classify(8192).OutputTokens!=512||
            LinuxAvailable(["MemFree: 999 kB","MemAvailable: 4194304 kB"])!=4096||
            LinuxAvailable(["MemFree: 999 kB"])!=null||LinuxAvailable(["MemAvailable: -1 kB"])!=null||
            LinuxAvailable(["MemAvailable: 999 MB"])!=null)
            throw new InvalidOperationException("Local AI memory admission boundary");
    }
}
