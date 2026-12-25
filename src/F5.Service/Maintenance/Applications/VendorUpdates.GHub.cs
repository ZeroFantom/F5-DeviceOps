using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Security.Cryptography;

static partial class VendorUpdates {
    // The global release notes list a minimum across platforms. The installed client knows
    // whether Logitech has offered another build on this PC's channel.
    static bool CheckGHubClient(Version? installed,Version? published)=>
        installed!=null;

    static Version? ClientVersion(string file){
        LauncherWorkflow.RequireOrdinaryFile(file);
        var version=ParseAppVersion(System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion);
        // Some GUI executables advertise a renderer version instead of the Logitech release.
        return version is {Major:>=2000 and <=2099,Minor:>=1 and <=12}?version:null;
    }

    static Version? InstalledGHub(string file,Version before,string digest){
        var inventory=AppVersion(true);
        if(inventory==null||inventory<before||!File.Exists(file))return null;
        var client=ClientVersion(file);
        if(client!=null&&client!=inventory)return null;
        if(inventory==before)return inventory;
        // A new uninstall record alone can appear during extraction. Verify that the program changed too.
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length is <=0 or >1024L*1024*1024)return null;
        return Convert.ToHexString(SHA256.HashData(stream))==digest?null:inventory;
    }

    static async Task<string> NativeGHub(Job job,Version before,Version? published,Action<string> progress,Func<Task<string>> refresh,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe");
        var info=published==null?"Публичный каталог недоступен":$"В каталоге {published}";
        progress($"G HUB {before} · {info}. Проверяем обновление через приложение.");
        if(!File.Exists(file))throw new IOException("G HUB найден в реестре, но файл приложения в Program Files не найден. Проверьте установку.");
        LauncherWorkflow.RequireOrdinaryFile(file);
        string digest;
        await using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(stream.Length is <=0 or >1024L*1024*1024)throw new IOException("Не удалось проверить файл приложения G HUB.");
            if(ClientVersion(file) is {} client&&before!=client)
                throw new IOException("Версии файла и записи установки G HUB различаются. Дождитесь окончания обновления на станции.");
            digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,cancel));
        }
        string code;
        if(job.Origin==F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin){
            progress("G HUB · проверка в установленном приложении через обычный Agent, без запуска установщика.");
            code=await GHubClientDispatch.Run(job,digest,cancel,progress);
        }else{
            using var worker=await WorkerLaunch.Prepare(job,progress,cancel);
            code=await InteractiveInstall.Run(job.Kind,job.Id,digest,progress,beforeVersion:before.ToString(),cancel:cancel);
        }
        if(code=="checked"&&InstalledGHub(file,before,digest)==before)
            return $"G HUB {before} · проверка запрошена. Приложение не предложило загрузку или установку. Версия не изменилась, актуальность не подтверждена.";
        if(code=="current"){
            if(InstalledGHub(file,before,digest)!=before)
                throw new IOException("Состояние G HUB изменилось во время проверки. Обновите опись ПО.");
            return $"Logitech G HUB {before}. Приложение сообщает, что обновлений нет.";
        }
        if(InstallerProtocol.GHubNoticeFailure(code) is {} failure)throw new IOException(failure);
        if(code is not ("download" or "install" or "uncertain" or "checked"))throw new IOException(code switch{
            "hub-session"=>"Не удалось подтвердить права Agent и G HUB после проверки сеанса. Проверьте владельца процесса и права пользователя на станции.",
            "hub-installer"=>"Идёт установка или обновление приложения. Дождитесь окончания и повторите проверку G HUB.",
            "hub-preparation"=>"Служба не подтвердила закрытие несовместимого G HUB. Проверьте пользовательский сеанс, обновите Agent и Service.",
            "hub-busy"=>"Сеанс Agent занят или разрешение на проверку отозвано. Повторное действие не выполнялось.",
            "not-running" or "hidden"=>"Главное окно G HUB недоступно. Откройте G HUB из трея в том же сеансе Windows и повторите проверку.",
            "unverified"=>"Не удалось подтвердить подпись, путь или версию файла Logitech G HUB. Обновление не запущено.",
            "locked"=>"Разблокируйте рабочий стол Windows на станции.",
            "game"=>"На станции обнаружена игра. Завершите её перед обновлением G HUB.",
            "windows"=>"Не удалось выбрать главное окно G HUB. Закройте дополнительные окна и диалоги приложения.",
            "changed"=>"Окно G HUB изменилось во время проверки. Дождитесь окончания запуска приложения.",
            "ambiguous"=>"G HUB не предоставил однозначную кнопку обновления. Проверьте диалоги и страницу обновлений.",
            "timeout"=>"G HUB не подтвердил готовность за отведённое время. Проверьте состояние обновления в приложении.",
            "blocked"=>"Предыдущая версия Worker не подтвердила доступ к окну. Обновите Agent и Service.",
            "navigation"=>"Окно G HUB найдено. Не удалось перейти в общие настройки.",
            "updates-tab"=>"В настройках G HUB не найдена вкладка «Обновления».",
            "updates-page"=>"Вкладка обновлений G HUB открыта. Не удалось подтвердить версию или кнопку проверки.",
            "check-timeout"=>"Проверка запрошена. G HUB не вернул результат за 45 секунд. Повторного нажатия не было.",
            _=>"Окно G HUB найдено. Не удалось распознать состояние обновления."
        });
        progress(code switch{
            "download"=>"G HUB · загрузка запрошена. Нажатие установки не подтверждено. Служба проверяет, изменится ли версия.",
            "install"=>"G HUB · запрошена установка. Ждём смены версии.",
            _=>"G HUB · результат действия неясен. Проверяем версию без повторного запуска."
        });
        try{
            var after=await WaitForGHub(before,()=>InstalledGHub(file,before,digest),()=>Task.Delay(TimeSpan.FromSeconds(4),cancel),150,cancel);
            return $"Logitech G HUB обновлён через приложение. Версия {before} → {after}.";
        }catch(IOException){
            try{await refresh();}catch(Exception e) when(e is not OutOfMemoryException){}
            throw;
        }
    }

    static async Task<Version> WaitForGHub(Version before,Func<Version?> read,Func<Task> delay,int attempts,CancellationToken cancel=default){
        Version? last=null;
        for(var i=0;i<attempts;i++){
            cancel.ThrowIfCancellationRequested();
            if(i!=0)await delay();
            cancel.ThrowIfCancellationRequested();
            Version? value=null;
            try{value=read();}
            catch(Exception e) when(e is InvalidDataException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
            // Windows Installer can briefly remove or replace the uninstall key.
            if(value>before&&value==last)return value;
            last=value;
        }
        throw new IOException($"G HUB · новая версия не подтверждена. Исходная {before}, сейчас {last?.ToString()??"нет данных"}. Проверьте загрузку и кнопку установки в G HUB → Настройки → Обновления.");
    }

    static void GHubSelfTest(){
        GHubClientDispatch.SelfTest().GetAwaiter().GetResult();
        var v=new Version(2026,8,1032158,0);
        var catalog=new Version(2026,8,1032158);
        var next=new Version(2026,8,1032160,0);
        var r=new InstallerRequest(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,new string('A',64),DateTimeOffset.UtcNow,null,v.ToString());
        if(!CheckGHubClient(v,catalog)||!CheckGHubClient(v,null)||!CheckGHubClient(v,next)||CheckGHubClient(null,catalog)||
            !InstallerProtocol.Valid(r)||!InstallerProtocol.GHubClient(r)||InstallerProtocol.GHubClient(r with{BeforeVersion=null})||
            InstallerProtocol.Valid(r with{Kind=CommandId.UpdateNvidiaApp})||InstallerProtocol.Valid(r with{ProfileSha256=r.Sha256})||
            InstallerProtocol.Valid(r with{BeforeVersion="unknown"})||InstallerProtocol.Valid(r with{Sha256=""})||
            new[]{"checked","navigation","updates-tab","updates-page","check-timeout","notice-title","notice-buttons","notice-scope","notice-blocked","notice-stuck"}.Any(code=>!InstallerProtocol.GHubResult(code))||
            InstallerProtocol.GHubResult("notice-other")||
            InstallerProtocol.GHubResult("ok"))throw new Exception("G HUB client request routing");
        Version Observe(params Version?[] values){
            int index=0;
            return WaitForGHub(v,()=>values[index++],()=>Task.CompletedTask,values.Length).GetAwaiter().GetResult();
        }
        if(Observe(v,null,next,next)!=next)throw new Exception("G HUB version not confirmed");
        using var stop=new CancellationTokenSource();
        int reads=0;
        try{
            WaitForGHub(v,()=>{reads++;return next;},()=>{stop.Cancel();return Task.CompletedTask;},3,stop.Token).GetAwaiter().GetResult();
            throw new Exception("Cancelled G HUB observation confirmed an install");
        }catch(OperationCanceledException e) when(e.CancellationToken==stop.Token&&reads==1){}
        try{Observe(next,null,v,catalog,v);throw new Exception("Unchanged G HUB version accepted");}catch(IOException){}
    }
}
