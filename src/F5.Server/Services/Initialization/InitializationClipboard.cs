using System.Diagnostics;
using System.Text;

/// <summary>Explicit copy from the interactive console. Pass the code only on stdin
/// to an installed system clipboard utility, never in arguments or through a shell.</summary>
internal static class InitializationClipboard {
    static ProcessStartInfo? Tool(){
        if(OperatingSystem.IsWindows())
            return new(Path.Combine(Environment.SystemDirectory,"clip.exe"));
        if(!OperatingSystem.IsLinux())return null;
        static bool Set(string name)=>!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name));
        if(Set("SSH_CONNECTION")||Set("SSH_TTY"))return null;
        if(Set("WAYLAND_DISPLAY")&&File.Exists("/usr/bin/wl-copy"))
            return new("/usr/bin/wl-copy","--type text/plain");
        if(Set("DISPLAY")){
            if(File.Exists("/usr/bin/xclip"))return new("/usr/bin/xclip","-selection clipboard");
            if(File.Exists("/usr/bin/xsel"))return new("/usr/bin/xsel","--clipboard --input");
        }
        return null;
    }

    internal static async Task<bool> Copy(string code,CancellationToken ct){
        var info=Tool();
        if(info==null)return false;
        info.UseShellExecute=false;
        info.CreateNoWindow=true;
        info.RedirectStandardInput=true;
        info.StandardInputEncoding=Encoding.ASCII; // Setup codes contain only uppercase hex.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var process=new Process{StartInfo=info};
        try{
            if(!process.Start())return false;
            using(var writer=process.StandardInput)await writer.WriteAsync(code.AsMemory(),timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode==0;
        }catch(OperationCanceledException){
            try{if(!process.HasExited)process.Kill();}catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            ct.ThrowIfCancellationRequested();
            return false;
        }catch(Exception e) when(e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){
            return false;
        }
    }
}
