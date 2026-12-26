using F5.Shared;
using System.Diagnostics;
using StationFiles=F5.Shared.DeviceOpsDefaults.Station;
internal static class AgentImageObservation{
    // All Agent modes share the executable: the presence of its image proves
    // neither the tray mode nor a responsive process.
    internal static string Observe(){
        Process[] processes=[];
        try{
            processes=Process.GetProcessesByName("F5.Agent");
            if(processes.Length==0)return "not-observed";
            if(processes.Length>32)return "unknown";
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
            bool uncertain=false;
            foreach(var p in processes){
                try{
                    var path=p.MainModule?.FileName;
                    if(path==null){uncertain=true;continue;}
                    if(string.Equals(path,expected,StringComparison.OrdinalIgnoreCase)&&!p.HasExited)return "present";
                }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException){uncertain=true;}
            }
            return uncertain?"unknown":"not-observed";
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException){return "unknown";}
        finally{foreach(var p in processes)p.Dispose();}
    }
}
