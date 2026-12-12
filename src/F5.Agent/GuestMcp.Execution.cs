using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    // Исполняет только фиксированные действия после проверки в основном MCP-диспетчере.
    static async Task<GuestActionResult> Execute(GuestAction a,CancellationToken ct,Func<bool> allowed){
        try{
            ct.ThrowIfCancellationRequested();
            var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            switch(a.Name){
                case "apex_launch": {
                    // Guest session only, fixed app ID. No process termination, elevation, validation or repair.
                    using var self=Process.GetCurrentProcess();var session=self.SessionId;
                    var running=Process.GetProcessesByName("r5apex");
                    try{if(running.Any(p=>p.SessionId==session))return new(true,"Процесс Apex уже запущен. Если окно не появилось, обратитесь к администратору.");}finally{foreach(var p in running)p.Dispose();}
                    var steam=Process.GetProcessesByName("steam");
                    try{if(!steam.Any(p=>p.SessionId==session))return new(false,"Сначала откройте Steam и войдите в свой аккаунт. "+ApexHelp);}finally{foreach(var p in steam)p.Dispose();}
                    var roots=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"),@"C:\SteamLibrary",@"D:\SteamLibrary",@"C:\Steam",@"D:\Steam",@"D:\Games\Steam",@"D:\Games"};
                    if(!roots.Any(root=>File.Exists(Path.Combine(root,"steamapps","appmanifest_1172470.acf"))&&File.Exists(Path.Combine(root,"steamapps","common","Apex Legends","r5apex.exe"))))return new(false,"Установка Apex не подтверждена в стандартных папках Steam. "+ApexHelp);
                    Process.Start(new ProcessStartInfo("steam://run/1172470"){UseShellExecute=true})?.Dispose();
                    return new(true,"Запрос на запуск Apex передан Steam. Если игра не открылась, сообщите код ошибки.");
                }
                case "browser_wiki_search":
                case "browser_wiki_sections":
                case "browser_wiki_section":
                    return await GuestBrowserPilot.Run(a.Name,a.Value!,allowed,ct);
                case "open_browser":
                case "open_page":
                case "browser_search":
                    Process.Start(new ProcessStartInfo(GuestBrowserCommands.Url(a.Name,a.Value)){UseShellExecute=true})?.Dispose();
                    return new(true,"Открываю браузер. Пожалуйста, проверьте окно.");
                case "rgb_pc":
                case "rgb_mouse":
                    var result=await Maintenance.Run(new Job(Guid.NewGuid().ToString("N"),a.Name=="rgb_pc"?"rgb-pc":"rgb-mouse",DateTimeOffset.UtcNow,Color:a.Value));
                    return result.State=="completed"?new(true,"Запрос на изменение подсветки выполнен. Пожалуйста, проверьте цвет."):new(false,"К сожалению, изменить подсветку не удалось. Пожалуйста, обратитесь к администратору.");
                case "fixnet_launch":
                    var fix=Path.Combine(pf,"Fixnet","Fixnet.exe");
                    if(!File.Exists(fix))return new(false,"Fixnet не найден. Пожалуйста, обратитесь к администратору.");
                    Process.Start(new ProcessStartInfo(fix){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(fix)!})?.Dispose();
                    return new(true,"Запрос на запуск Fixnet отправлен. Проверьте окно приложения.");
                case "warp_connect":
                    var warp=Path.Combine(pf,"Cloudflare","Cloudflare WARP","warp-cli.exe");
                    if(!File.Exists(warp))return new(false,"WARP не найден. Пожалуйста, обратитесь к администратору.");
                    if(!await RunFixed(warp,"connect",ct))return new(false,"Не удалось включить WARP. Пожалуйста, обратитесь к администратору.");
                    return new(true,"WARP принял запрос на подключение. Проверьте состояние соединения.");
                case "apex_warp":
                    if(!F5.Network.WarpFallback.Ready())return new(false,"Резервный WARP не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await F5.Network.WarpFallback.Run(ct));
                case "apex_network_fix":
                    if(!F5.Network.ApexNetwork.Ready())return new(false,"Сетевой профиль Apex не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await Task.Run(()=>F5.Network.ApexNetwork.Run(false,ct),ct));
                case "zapret_start":
                    // Same approved installed service as the administrator's network fix.
                    if(!F5.Network.ApexNetwork.Ready())return new(false,"Профиль Zapret не утверждён на этом ПК. Обратитесь к администратору.");
                    return new(true,await Task.Run(()=>F5.Network.ApexNetwork.Run(false,ct),ct));
                default:return new(false,Denied);
            }
        }catch(OperationCanceledException){throw;}catch{return new(false,"К сожалению, выполнить действие не удалось. Возможно, потребуется помощь администратора.");}
    }
    static async Task<bool> RunFixed(string exe,string arg,CancellationToken ct){
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add(arg);
        using var child=Process.Start(start);if(child==null)return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(15));
        try{var output=child.StandardOutput.ReadToEndAsync(limit.Token);var errors=child.StandardError.ReadToEndAsync(limit.Token);await child.WaitForExitAsync(limit.Token);await output;await errors;return child.ExitCode==0;}
        catch{try{if(!child.HasExited)child.Kill();}catch{}ct.ThrowIfCancellationRequested();return false;}
    }
}
