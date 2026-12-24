using F5.Shared;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace F5.AgentInternal;
internal static class DesktopImages {
    // Re-encode raster pixels only. Icons never reference an executable supplied by the administrator.
    internal static string Save(byte[] input,string folder,bool icon){
        using var source=new MemoryStream(input,false);
        using var image=Image.FromStream(source,false,true);
        if(icon?(image.Width>128||image.Height>128||image.RawFormat.Guid!=ImageFormat.Png.Guid):
            (image.Width>3840||image.Height>2160||image.RawFormat.Guid!=ImageFormat.Jpeg.Guid))throw new InvalidDataException();
        using var bitmap=new Bitmap(image);
        using var stream=new MemoryStream();
        if(icon){
            using var png=new MemoryStream();bitmap.Save(png,ImageFormat.Png);
            using var w=new BinaryWriter(stream,System.Text.Encoding.UTF8,true);
            w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)1);
            w.Write((byte)image.Width);w.Write((byte)image.Height);w.Write((ushort)0);
            w.Write((ushort)1);w.Write((ushort)32);w.Write((int)png.Length);w.Write(22);w.Write(png.ToArray());
        }else bitmap.Save(stream,ImageFormat.Jpeg);
        var bytes=stream.ToArray();
        var storage=Directory.CreateDirectory(Path.Combine(folder,"desktop-images")).FullName;
        if(!DesktopShortcutRepair.Local(storage)||!DesktopShortcutRepair.NoLinks(storage))throw new IOException();
        var name=Convert.ToHexString(SHA256.HashData(bytes));
        var file=Path.Combine(storage,name+(icon?".ico":".jpg"));
        if(File.Exists(file)){
            if(!DesktopShortcutRepair.NoLinks(file)||new FileInfo(file).Length!=bytes.Length||
                !File.ReadAllBytes(file).SequenceEqual(bytes))throw new IOException();
        }else{
            using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(bytes);output.Flush(true);
        }
        return file;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool SystemParametersInfo(uint action,uint arg,string value,uint flags);
    static async Task<bool> LockScreen(string path,CancellationToken ct){
        // Use the signed-in user's WinRT personalization API, never system-wide policy keys.
        const string script="""
            $ErrorActionPreference='Stop'
            Add-Type -AssemblyName System.Runtime.WindowsRuntime
            [Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime] | Out-Null
            [Windows.System.UserProfile.LockScreen,Windows.System.UserProfile,ContentType=WindowsRuntime] | Out-Null
            $convert=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
                $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Length -eq 1 -and $_.GetGenericArguments().Length -eq 1
            } | Select-Object -First 1
            $op=[Windows.Storage.StorageFile]::GetFileFromPathAsync($env:F5_DESKTOP_IMAGE)
            $file=$convert.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null,@($op)).GetAwaiter().GetResult()
            $set=[Windows.System.UserProfile.LockScreen]::SetImageFileAsync($file)
            [System.WindowsRuntimeSystemExtensions]::AsTask($set).GetAwaiter().GetResult()
            """;
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory};
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",script})start.ArgumentList.Add(arg);
        start.Environment["F5_DESKTOP_IMAGE"]=path;
        using var process=Process.Start(start);
        if(process==null)return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try{await process.WaitForExitAsync(timeout.Token);return process.ExitCode==0;}
        catch(OperationCanceledException){if(!process.HasExited)process.Kill();return false;}
    }
    internal static async Task<DesktopTaskResult> Apply(DesktopTask job,string folder,CancellationToken ct){
        if(!DesktopAppearance.ValidBackground(job.Background))return new(job.Id,false,"Некорректное изображение.");
        var bg=job.Background!;
        var path=await Task.Run(()=>Save(bg.Jpeg,folder,false),ct);
        var success=true;
        var summary=new List<string>();
        if(bg.Target is "desktop" or "both"){
            bool changed=DesktopShell.CommandReady()&&SystemParametersInfo(20,0,path,3);
            success&=changed;
            summary.Add(changed?"Обои рабочего стола установлены.":"Обои рабочего стола не применены. Проверьте занятость ПК и разрешения Windows.");
        }
        if(bg.Target is "lock" or "both"){
            bool changed=false;
            try{changed=DesktopShell.CommandReady()&&await LockScreen(path,ct);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
            success&=changed;
            summary.Add(changed?"Экран блокировки обновлён.":"Экран блокировки не изменён. Проверьте политику персонализации и доступность сеанса.");
        }
        return new(job.Id,success,string.Join(' ',summary));
    }
}
