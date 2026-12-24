using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    // Исполняет только фиксированные действия после проверки в основном MCP-диспетчере.
    async Task<GuestActionResult> Execute(GuestAction a,CancellationToken ct,Func<bool> allowed){
        try{
            ct.ThrowIfCancellationRequested();
            var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            switch(a.Name){
                case ToolIds.Apex: {
                    // Guest session only, fixed app ID. No process termination, elevation, validation or repair.
                    using var self=Process.GetCurrentProcess();var session=self.SessionId;
                    var running=Process.GetProcessesByName("r5apex");
                    try{if(running.Any(p=>p.SessionId==session))return new(true,"Процесс Apex уже запущен. Если окно не появилось, обратитесь к администратору.");}finally{foreach(var p in running)p.Dispose();}
                    var steam=Process.GetProcessesByName("steam");
                    string? client=null;
                    try{
                        var active=steam.FirstOrDefault(p=>p.SessionId==session);
                        if(active==null)return new(false,"Сначала откройте Steam и войдите в свой аккаунт. "+ApexHelp);
                        try{client=active.MainModule?.FileName;}catch(System.ComponentModel.Win32Exception){}
                    }finally{foreach(var p in steam)p.Dispose();}
                    if(!SoftwareInventory.SteamGamePresent(1172470,@"Apex Legends\r5apex.exe",client))return new(false,"Установка Apex не подтверждена в библиотеках Steam. "+ApexHelp);
                    Process.Start(new ProcessStartInfo("steam://run/1172470"){UseShellExecute=true})?.Dispose();
                    return new(true,"Запрос на запуск Apex передан Steam. Если игра не открылась, сообщите код ошибки.");
                }
                case ToolIds.WikiSearch:
                case ToolIds.WikiSections:
                case ToolIds.WikiSection:
                    return await GuestBrowserPilot.Run(a.Name,a.Value!,allowed,ct);
                case ToolIds.Browser:
                case ToolIds.Page:
                case ToolIds.Search:
                    Process.Start(new ProcessStartInfo(GuestBrowserCommands.Url(a.Name,a.Value)){UseShellExecute=true})?.Dispose();
                    return new(true,"Открываю браузер. Пожалуйста, проверьте окно.");
                case ToolIds.PcRgb:
                case ToolIds.MouseRgb:
                case ToolIds.BoardRgb:
                case ToolIds.MemoryRgb:
                case ToolIds.KeyboardRgb:{
                    // Use the narrow guest paths. No install, service reconfiguration,
                    // startup edits or persistence of the guest's choice.
                    bool RgbAllowed()=>!ct.IsCancellationRequested&&Dispatcher.UIThread.Invoke(allowed,DispatcherPriority.Send,ct,TimeSpan.FromSeconds(1));
                    await Task.Run(async()=>{
                        if(!RgbAllowed())throw new InvalidOperationException();
                        if(a.Name==ToolIds.KeyboardRgb){
                            await PcLighting.PreparePeripheral(RgbAllowed,ct,guest:true);
                            await UcalLighting.ApplyGuest(keyboardOwner,a.Value!,RgbAllowed,ct);
                        }else if(a.Name==ToolIds.MouseRgb){
                            await Lighting.ApplyMouse(a.Value!,RgbAllowed,ct:ct,guest:true);
                        }else{
                            var target=a.Name switch{ToolIds.BoardRgb=>MaintenanceJobs.MsiBoard,ToolIds.MemoryRgb=>MaintenanceJobs.MsiRam,_=>CommandId.RgbPc};
                            await PcLighting.Apply(target,a.Value!,RgbAllowed,ct,guest:true);
                        }
                    },ct);
                    return new(true,a.Name==ToolIds.KeyboardRgb?"Цвет клавиатуры изменён до выхода из профиля.":"Цвет изменён. Проверьте подсветку.");
                }
                case ToolIds.Fixnet:
                    var fix=Path.Combine(pf,"Fixnet","Fixnet.exe");
                    if(!File.Exists(fix))return new(false,"Fixnet не найден. Пожалуйста, обратитесь к администратору.");
                    Process.Start(new ProcessStartInfo(fix){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(fix)!})?.Dispose();
                    return new(true,"Запрос на запуск Fixnet отправлен. Проверьте окно приложения.");
                case ToolIds.Warp:
                case ToolIds.ApexWarp:
                case ToolIds.ApexNetwork:
                case ToolIds.Zapret:
                    // Both combined WARP tools explicitly request Zapret. Independent
                    // operations such as Fixnet do not use this path.
                    if(!zapret.Allowed())return new(false,RegionDenied);
                    bool withWarp=a.Name is ToolIds.Warp or ToolIds.ApexWarp;
                    if(!F5.Network.ApexNetwork.Ready())return new(false,"Профиль Zapret не утверждён на этом ПК. Обратитесь к администратору.");
                    if(withWarp&&!F5.Network.WarpFallback.Ready())return new(false,"Резервный WARP не утверждён на этом ПК. Обратитесь к администратору.");
                    string message;
                    try{
                        message=await Task.Run(()=>F5.Network.ApexNetwork.Run(false,ct,zapret.Allowed),ct);
                    }catch(F5.Network.ApexNetwork.RegionUnavailable){return new(false,RegionDenied);}
                    if(!withWarp)return new(true,message);
                    if(!allowed())return new(false,Denied);
                    if(!zapret.Allowed())return new(false,RegionDenied);
                    // The profile is already active. Calling WarpFallback.Run would start it twice.
                    return new(true,await F5.Network.WarpFallback.ConnectPrepared(ct));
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
