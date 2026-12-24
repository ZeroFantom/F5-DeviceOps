using F5.Shared;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal;

// Read only the interactive user's personalization sources. Never capture the
// framebuffer, read another user's profile or take ownership of SystemData.
internal static class DesktopBackgroundCapture {
    const int MaxInput=32*1024*1024;
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool SystemParametersInfo(uint action,uint arg,StringBuilder value,uint flags);
    static byte[]? Wallpaper(){
        const uint SpiGetDesktopWallpaper=0x0073;
        var buffer=new StringBuilder(32768);
        if(!SystemParametersInfo(SpiGetDesktopWallpaper,(uint)buffer.Capacity,buffer,0))return null;
        var path=buffer.ToString();
        if(!DesktopShortcutRepair.NoLinks(path))return null;
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(input.Length is <32 or >MaxInput)return null;
        var bytes=new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return Encode(bytes);
    }
    const string ReadLockScreen="""
        $ErrorActionPreference='Stop'
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        [Windows.System.UserProfile.LockScreen,Windows.System.UserProfile,ContentType=WindowsRuntime] | Out-Null
        $image=[Windows.System.UserProfile.LockScreen]::GetImageStream()
        if($null -eq $image -or $image.Size -lt 32 -or $image.Size -gt 33554432){exit 2}
        $stream=[System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($image)
        try{$stream.CopyTo([Console]::OpenStandardOutput())}finally{$stream.Dispose()}
        """;
    static async Task<byte[]?> LockScreen(CancellationToken ct){
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.SystemDirectory};
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",ReadLockScreen})start.ArgumentList.Add(arg);
        using var process=Process.Start(start);
        if(process==null)return null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try{
            var output=process.StandardOutput.BaseStream;
            var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,timeout.Token);
            using var image=new MemoryStream();
            var buffer=new byte[65536];
            int count;
            while((count=await output.ReadAsync(buffer,timeout.Token))!=0){
                if(image.Length+count>MaxInput)throw new InvalidDataException();
                image.Write(buffer,0,count);
            }
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            return process.ExitCode==0&&image.Length>0?Encode(image.ToArray()):null;
        }finally{if(!process.HasExited)process.Kill();}
    }
    static byte[]? Encode(byte[] bytes){
        // Restrict GDI+ to common raster formats. Re-render pixels to drop paths,
        // EXIF, thumbnails, color profiles and other embedded metadata.
        var b=bytes.AsSpan();
        if(!b.StartsWith(new byte[]{0xff,0xd8,0xff})&&!b.StartsWith(new byte[]{137,80,78,71,13,10,26,10})&&!b.StartsWith("BM"u8))return null;
        using var file=new MemoryStream(bytes,false);
        using var source=Image.FromStream(file,false,false);
        if(source.Width<=0||source.Height<=0||(long)source.Width*source.Height>48_000_000)return null;
        var scale=Math.Min(1,Math.Min(3840d/source.Width,2160d/source.Height));
        using var bitmap=new Bitmap(Math.Max(1,(int)(source.Width*scale)),Math.Max(1,(int)(source.Height*scale)),PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(bitmap)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(source,0,0,bitmap.Width,bitmap.Height);
        }
        var jpeg=ImageCodecInfo.GetImageEncoders().First(e=>e.FormatID==ImageFormat.Jpeg.Guid);
        foreach(long quality in new[]{90,78,64,48,30}){
            using var options=new EncoderParameters(1);
            options.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,quality);
            using var encoded=new MemoryStream();
            bitmap.Save(encoded,jpeg,options);
            if(encoded.Length>DesktopBackdrops.MaxBytes)continue;
            var data=encoded.ToArray();
            if(DesktopAppearance.ValidBackground(new("desktop",data)))return data;
        }
        return null;
    }
    internal static async Task<(DesktopBackdrops? Images,string Summary)> Read(string? choice,CancellationToken ct){
        var notes=new List<string>();
        async Task<byte[]?> ReadOne(string name,Func<Task<byte[]?>> read){
            ct.ThrowIfCancellationRequested();
            byte[]? value=null;
            try{value=await read();}
            catch(Exception) when(!ct.IsCancellationRequested){/* Other images and the layout may still be usable. */}
            notes.Add(name+(value!=null?" · сохранено.":" · фон недоступен в Windows."));
            return value;
        }
        var desktop=choice is "desktop" or "both"?await ReadOne("Рабочий стол",()=>Task.FromResult(Wallpaper())):null;
        var screen=choice is "lock" or "both"?await ReadOne("Экран блокировки",()=>LockScreen(ct)):null;
        return (desktop==null&&screen==null?null:new(desktop,screen),string.Join(' ',notes));
    }
    internal static void SelfTest(){
        var request=new LocalAgentRequest(Guid.NewGuid().ToString("N"),new string('b',64),"GET",LocalTransport.DesktopWorkPath,null);
        if(!LocalTransport.Valid(request)||!LocalTransport.Valid(request with{Path="desktop/work?shortcuts=1"})||
            LocalTransport.Valid(request with{Path=request.Path+"&path=x"})||LocalTransport.Valid(request with{Path="desktop/work?shortcuts=0"})||
            LocalTransport.Valid(request with{Method="POST",Body="{}"}))throw new Exception("Desktop relay contract");
        if(OperatingSystem.IsWindows())TestEncoding();
        Console.WriteLine("PASS: fixed desktop work IPC routes and image contract");
    }
    static void TestEncoding(){
        using var image=new Bitmap(4000,300);
        using var input=new MemoryStream();
        image.Save(input,ImageFormat.Png);
        var jpeg=Encode(input.ToArray())??throw new InvalidDataException("Wallpaper encoding");
        using var data=new MemoryStream(jpeg);
        using var normalized=Image.FromStream(data);
        if(normalized.Width!=3840||normalized.Height!=288||!new DesktopBackdrops(jpeg,null).ValidFor("desktop"))
            throw new Exception("Desktop background scaling");
    }
}
