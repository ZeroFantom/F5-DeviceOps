using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Reflection;
using F5.Shared;

namespace F5.AgentInternal.Setup;

internal static class Program {
    [STAThread] internal static int RunMode(string[] args){
        if(args.Length==2&&args[0]=="--managed-install")return SetupForm.ManagedInstall(args[1]).GetAwaiter().GetResult();
        if(args is ["--managed-install-stdin"])return SetupForm.ManagedInstallFromStdin().GetAwaiter().GetResult();
        if(args is ["--managed-updater-replace",var id,var previous,var keyFingerprint,var kitHash])return SetupForm.ManagedUpdaterReplace(id,previous,keyFingerprint,kitHash).GetAwaiter().GetResult();
        if(args is ["--managed-updater-handoff"])return SetupForm.ManagedUpdaterHandoff().GetAwaiter().GetResult();
        if(args is ["--station-upgrade"]){
            InstallationLog.Begin();
            InstallationLog.Write("Проверка установленного клиента F5");
            try{
                var result=SetupForm.UpgradeUnattended().GetAwaiter().GetResult();
                if(result!=0)return result;
                InstallationLog.Write("Служба запущена. Регистрация сохранена.");
                return 0;
            }catch(Exception e){return InstallationLog.Error(e);}
        }
        if(args.Length!=0)return 2;
        return EntryPoint.RunWindow(()=>new SetupForm());
    }
}

sealed partial class SetupForm : F5Dialog {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    static readonly string Agent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent");
    static readonly string Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps");
    static readonly string Kit=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    static readonly string Self=Environment.ProcessPath!;
    static readonly string ServiceName=StationFiles.ServiceName;
    static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true};
    readonly TextBox output=new(){AcceptsReturn=true,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=140};
    readonly TabControl commands=new();
    readonly ProgressBar progress=new(){IsIndeterminate=true,IsVisible=false,Height=5};
    readonly Dictionary<string,WrapPanel> groups=new();
    WrapPanel Group(string name){if(groups.TryGetValue(name,out var existing))return existing;var flow=new WrapPanel{Margin=new Thickness(10)};commands.Items.Add(new TabItem{Header=name,Content=new ScrollViewer{Content=flow,MaxHeight=280}});groups[name]=flow;return flow;}
    static string Category(string n)=>n.Contains("Worker")||n.Contains("FlaUI")||n.Contains("автоматизац")||n=="Scenario Studio"?"Автоматизация":n.Contains("релиз")||n.Contains("ключ выпуска")||n.Contains("обновления")?"Релизы":n.Contains("сервер")||n.Contains("HTTPS-адрес")||n.Contains("сайт")?"Сервер":n.Contains("Удалить")||n.Contains("Очистить")||n.Contains("Восстановить компоненты")||(n=="Диагностика"||n.Contains("старой версии")||n.Contains("миграцию")||n.Contains("из комплекта"))?"Диагностика и ремонт":"Игровой ПК";
    bool busy;
    static bool Admin {get{using var i=WindowsIdentity.GetCurrent();return new WindowsPrincipal(i).IsInRole(WindowsBuiltInRole.Administrator);}}
    public SetupForm():base("Обслуживание станции",900,660){
        var panel=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),Margin=new Thickness(20)};
        var subtitle=Ui.Text(Environment.MachineName+"  /  "+(Admin?"Администратор":"Обычный пользователь"),14);panel.Children.Add(subtitle);
        Grid.SetRow(commands,1);panel.Children.Add(commands);Grid.SetRow(output,2);panel.Children.Add(output);Grid.SetRow(progress,3);panel.Children.Add(progress);Body=panel;
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Add("Проверить и загрузить SDK подсветки",PrepareLighting);
        Add("Импорт Logitech LED SDK (x64)",()=>ImportRgbSdk("LogitechLedEnginesWrapper.dll"));
        Add("Открыть агент",()=>{NormalOnly();Start(Path.Combine(Agent,StationFiles.AgentExecutable));return Task.CompletedTask;});
        Add("Диагностика",Diagnose);
        Add("Проверить SSH и обновления",CheckReadiness);
        Add("Повторить настройку OpenSSH",RetrySsh);
        Add("Проверить переход со старой версии",MigrationCheck);
        Add("Обновить или восстановить компоненты из комплекта",UpgradeInstalledStation);
        Add("Восстановить прерванную миграцию",RecoverMigration);
        Add("Автозапуск и восстановление службы",EnableServiceStartup);
        if(!ProtectedAutomation.Bound)Add("Запустить FlaUI Worker",()=>{RequireAdmin();Start(Path.Combine(Agent,StationFiles.AgentExecutable),"--worker");return Task.CompletedTask;});
        Add("Сценарии установщиков FlaUI с сервера",ManageInstallerTrust);
        Add("Проверить незавершённую автоматизацию",ReviewAutomation);
        Add("Доверие к VODKA и GTA 6",ManageLocalGame);
        Add("Настроить автозапуск Worker",()=>WorkerStartup(true));
        Add("Отключить автозапуск Worker",()=>WorkerStartup(false));
        Add("Настроить доверие FlaUI к гостевым сценариям",ConfigureGuestScenarioTrust);
        if(!ProtectedAutomation.Bound)Add("Scenario Studio",async()=>{RequireAdmin();if(await Confirm("Остановите Worker и убедитесь, что нет активных задач. Открыть редактор?"))Start(Path.Combine(Agent,StationFiles.AgentExecutable),"--studio");});
        Add("Создать ключ выпуска",CreateReleaseKey);
        Add("Опубликовать подписанный релиз",()=>PublishRelease(false));
        Add("Включить подписанные обновления",EnableUpdater);
        Add("Обновить только Updater из комплекта",RepairUpdater);
        Add("Восстановить прерванную замену Updater",RecoverUpdaterRepair);
        Add("Отключить управляемый OpenSSH",async()=>{RequireAdmin();if(await Confirm("Отключить только OpenSSH, установленный F5?")){await ManagedSsh.Run(Root,"disable",null,null,CancellationToken.None);Say("OpenSSH отключён.");}});
        
        Add("Удалить компоненты F5 с ПК",Remove);
        Add("Очистить настройки агента текущего пользователя",RemoveUser);
        if(!ProtectedAutomation.Bound)Add("Открыть с правами администратора",()=>{if(!Admin)Process.Start(new ProcessStartInfo(Self,"--setup"){UseShellExecute=true,Verb="runas"});return Task.CompletedTask;});
        Say("Первичное подключение выполняется через доверенный Updater клуба или удалённое развёртывание в веб-панели F5. Это окно предназначено для обслуживания и диагностики установленных компонентов.");
    }
    void Add(string name,Func<Task> run){var b=Ui.Button(name);b.Click+=async(_,_)=>await Perform(run);Group(Category(name)).Children.Add(b);}
    async Task Perform(Func<Task> run){if(busy||!ProtectedAutomation.Allowed)return;busy=true;commands.IsEnabled=false;progress.IsIndeterminate=true;progress.IsVisible=true;try{await run();}catch(Exception e){Say("Ошибка: "+e.Message);}finally{commands.IsEnabled=true;busy=false;progress.IsVisible=false;}}
    void Say(string s){output.Text+=s+Environment.NewLine+Environment.NewLine;output.CaretIndex=output.Text.Length;}
    async Task<bool> Confirm(string s)=>ProtectedAutomation.Allowed&&await Ui.Confirm(this,s)&&ProtectedAutomation.Allowed;
    static void RequireAdmin(){if(!ProtectedAutomation.Allowed||!Admin)throw new InvalidOperationException("Откройте обслуживание F5 Agent с правами администратора отдельной кнопкой.");}
    static void NormalOnly(){if(Admin)throw new InvalidOperationException("Откройте обычное (не повышенное) окно обслуживания F5 Agent.");}
    static void Start(string target,string? arg=null){var p=new ProcessStartInfo(target){UseShellExecute=true};if(File.Exists(target))p.WorkingDirectory=Path.GetDirectoryName(target)!;if(arg!=null)p.ArgumentList.Add(arg);Process.Start(p);}
    static async Task<string> Run(string exe,params string[] args){var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,exe)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in args)p.ArgumentList.Add(a);using var proc=Process.Start(p)??throw new IOException("Не запущена системная утилита");var o=proc.StandardOutput.ReadToEndAsync();var e=proc.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await proc.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){proc.Kill();throw new TimeoutException("Системная операция не завершилась");}var result=(await o)+(await e);if(proc.ExitCode!=0){
            if(exe is "sc.exe" or "schtasks.exe")throw new InstallationFailure(exe+" завершил работу с кодом Windows "+proc.ExitCode+". Проверьте службу или задачу F5.");
            throw new IOException(exe+": код "+proc.ExitCode+". "+result);
        }
        return result;}
    static void Protect(string path,bool users=false){var d=new DirectorySecurity();d.SetAccessRuleProtection(true,false);foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})d.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));if(users)d.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));d.SetOwner(new SecurityIdentifier("S-1-5-32-544"));new DirectoryInfo(path).SetAccessControl(d);}
    static void NoLink(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылки в комплекте не разрешены: "+Path.GetFileName(path));}
    static void CopyTree(string source,string dest){NoLink(source);Directory.CreateDirectory(dest);foreach(var f in Directory.EnumerateFiles(source)){NoLink(f);File.Copy(f,Path.Combine(dest,Path.GetFileName(f)));}foreach(var d in Directory.EnumerateDirectories(source)){NoLink(d);CopyTree(d,Path.Combine(dest,Path.GetFileName(d)));}}
    async Task ImportRgbSdk(string name){
        RequireAdmin();
        if(name!="LogitechLedEnginesWrapper.dll")throw new IOException("Недопустимый SDK");
        var source=await Pick("DLL производителя (*.dll)|*.dll");if(source==null)return;
        NoLink(source);
        if(!string.Equals(Path.GetFileName(source),name,StringComparison.OrdinalIgnoreCase))throw new IOException("Выберите официальный файл "+name);
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length<512||input.Length>64L*1024*1024)throw new IOException("Недопустимый размер DLL");
        using(var pe=new System.Reflection.PortableExecutable.PEReader(input,System.Reflection.PortableExecutable.PEStreamOptions.LeaveOpen)){
            var header=pe.PEHeaders.CoffHeader;
            if(header.Machine!=System.Reflection.PortableExecutable.Machine.Amd64||(header.Characteristics&System.Reflection.PortableExecutable.Characteristics.Dll)==0)throw new IOException("Требуется x64 DLL");
        }
        input.Position=0;var hash=Convert.ToHexString(SHA256.HashData(input));input.Position=0;
        if(!await Confirm("Импортировать "+name+"? Используйте только SDK с официального сайта производителя. SHA-256: "+hash+". Проверка архитектуры и хеша не удостоверяет издателя. Существующий файл будет заменён."))return;
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-RgbSdk");
        Directory.CreateDirectory(dir);NoLink(dir);Protect(dir,true);
        var target=Path.Combine(dir,name);if(File.Exists(target))NoLink(target);
        var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await input.CopyToAsync(output);output.Flush(true);}
            using(var check=File.OpenRead(temp))if(!string.Equals(Convert.ToHexString(SHA256.HashData(check)),hash,StringComparison.Ordinal))throw new IOException("Хеш изменился");
            File.Move(temp,target,true);
            Say("SDK импортирован. Перезапустите Agent в свободном сеансе. SHA-256: "+hash);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    async Task<string?> Pick(string filter){
        if(!ProtectedAutomation.Allowed)return null;
        var path=await Ui.Pick(this,filter);
        return ProtectedAutomation.Allowed?path:null;
    }
    sealed record Enrollment(int Schema,string Role,string Machine,string Server,string Id,string Token,bool AllowInsecureLab,string? AgentUser=null,string? AgentToken=null,string? ReleasePublicKey=null,SshProfile? Ssh=null,string? TlsPin=null);
    static string? EnrollmentError(Enrollment c,string machine){
        if(c.Schema!=1)return "Файл регистрации: неподдерживаемый формат.";
        if(c.Role!="service")return "Роль: требуется регистрация Service.";
        if(!string.Equals(c.Machine,machine,StringComparison.OrdinalIgnoreCase))return "Имя компьютера: файл выпущен для другой станции.";
        if(!Guid.TryParseExact(c.Id,"N",out _))return "ID станции: требуется GUID из 32 шестнадцатеричных символов.";
        if(c.Token is not {Length:64}||!c.Token.All(Uri.IsHexDigit))return "Токен Service: требуется 64 шестнадцатеричных символа.";
        if(!Uri.TryCreate(c.Server,UriKind.Absolute,out var u)||u.Scheme is not ("http" or "https"))return "Адрес Server: укажите абсолютный HTTPS-адрес.";
        if(u.Scheme!="https"&&!(u.IsLoopback&&c.AllowInsecureLab))return "Адрес Server: HTTP разрешён только в локальном тестовом режиме.";
        if(u.AbsolutePath!="/"||u.UserInfo.Length!=0||u.Query.Length!=0||u.Fragment.Length!=0)return "Адрес Server: только схема, имя хоста и порт, без логина, пути, параметров и фрагмента.";
        return null;
    }
    static Enrollment ReadEnrollment(string p){
        if(new FileInfo(p).Length>8192)throw new InvalidDataException("Файл регистрации слишком большой (максимум 8192 байта).");
        Enrollment c;
        try{c=JsonSerializer.Deserialize<Enrollment>(File.ReadAllText(p),Json)??throw new InvalidDataException("Файл регистрации: отсутствуют данные.");}
        catch(JsonException){throw new InvalidDataException("Файл регистрации: некорректный JSON или тип поля.");}
        if(EnrollmentError(c,Environment.MachineName) is {} reason)throw new InvalidDataException(reason);
        return c;
    }
    // Only the administrator of the target may invoke the headless installation.
    // The enrollment is machine-bound and read from a protected temporary directory.
    public static async Task<int> ManagedInstall(string file){try{RequireAdmin();var c=ReadEnrollment(file);if(c.AllowInsecureLab||!c.Server.StartsWith("https://",StringComparison.OrdinalIgnoreCase))return 2;return await InstallCore(c);}catch{return 1;}}
    /// <summary>Получает полномочия от повышенного Updater через унаследованный stdin, без временного файла.</summary>
    internal static async Task<int> ManagedInstallFromStdin(){
        if(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.BootstrapLog)=="1")InstallationLog.Begin(append:true);
        try{
            InstallationLog.Write("Проверка назначения и прав установки");
            RequireAdmin();
            using var input=Console.OpenStandardInput();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var grant=await ManagedInstallChannel.ReadAsync(input,Environment.MachineName,timeout.Token);
            var c=new Enrollment(1,"service",grant.Machine,grant.Server,grant.Id,grant.ServiceToken,false,
                grant.AgentUser,grant.AgentToken,grant.ReleasePublicKey,Ssh:grant.Ssh,TlsPin:grant.TlsPin);
            return await InstallCore(c,replaceClient:true);
        }catch(Exception e){return InstallationLog.Error(e);}
    }
    static async Task<int> InstallCore(Enrollment c,bool replaceClient=false){
        InstallationLog.Write("Проверка локального пользователя Agent и ключа выпуска");
        RequireAdmin();if(!LocalTls.ValidPin(c.TlsPin)||c.TlsPin!=null&&!c.Server.StartsWith("https://",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Invalid server TLS pin");SecurityIdentifier? agentSid=null;if(c.AgentUser!=null||c.AgentToken!=null){if(c.AllowInsecureLab||c.AgentUser==null||c.AgentToken is not {Length:64}||!c.AgentToken.All(Uri.IsHexDigit)||c.AgentToken==c.Token)throw new InvalidDataException("Некорректная отдельная регистрация агента");agentSid=ResolveAgentUser(c.AgentUser);}
        string? releaseKey=null;if(c.ReleasePublicKey!=null){if(c.AllowInsecureLab||!c.Server.StartsWith("https://",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Updater требует доверенного HTTPS.");releaseKey=ReleaseTrust.PublicKey(c.ReleasePublicKey);var source=Path.Combine(Kit,"updater");if(UpdaterBuild(source)!=ReleaseVersion.Current)return InstallationStatus.UpdaterSetup;}
        if(!replaceClient&&(Directory.Exists(Root)||Directory.Exists(Agent)))return InstallationStatus.StationExists;
        if(replaceClient&&RegisteredStationSettingsValid()){
            var existing=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
            if(existing?.Id==c.Id){
                if(!ManagedInstallChannel.Pending(Root,c.Id))return await UpgradeUnattended();
                if(existing.Token!=c.Token||existing.Server!=c.Server||existing.TlsPin!=c.TlsPin)
                    throw new InstallationFailure("Повторная установка не соответствует выданной регистрации.");
                InstallationLog.Write("Возобновление незавершённого первого подключения");
            }
        }
        string? sshIp=null;
        var sshProfile=c.Ssh==null?null:SshManagement.Validate(c.Ssh);
        if(sshProfile!=null){
            InstallationLog.Write("Проверка адреса сервера для OpenSSH");
            using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try{
                for(int attempt=0;attempt<3&&sshIp==null;attempt++){
                    if(attempt>0)await Task.Delay(TimeSpan.FromSeconds(attempt),ct.Token);
                    try{sshIp=await SshManagement.Discover(new Uri(c.Server),c.Id,c.Token,ct.Token,c.TlsPin);}
                    catch(System.Net.Sockets.SocketException) when(attempt<2){/* DNS is not ready yet. */}
                }
            }
            catch(Exception e) when(e is OperationCanceledException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException){
                return InstallationStatus.ManagementAddress;
            }
            if(sshIp==null)return InstallationStatus.ManagementAddress;
        }
        InstallationLog.Write("Проверка файлов Agent и Service");
        foreach(var part in new[]{"service","agent"}){var dir=Path.Combine(Kit,part);if(!File.Exists(Path.Combine(dir,"F5."+part+".exe"))||AssemblyName.GetAssemblyName(Path.Combine(dir,"F5.Shared.dll")).Version?.ToString(3)!=ReleaseVersion.Current)throw new InvalidDataException("Неполный комплект или несовпадение версий: "+part);CheckTree(dir);}
        using var replacement=replaceClient?await PrepareClientReplacement():null;
        InstallationLog.Write("Копирование файлов клиента F5");
        Directory.CreateDirectory(Root);Protect(Root);Directory.CreateDirectory(Agent);Protect(Agent,true);
        replacement?.RestoreManagedSsh();
        var pendingFile=Path.Combine(Root,ManagedInstallChannel.PendingFile);
        await Task.Run(()=>{
            CopyTree(Path.Combine(Kit,"service"),Path.Combine(Root,"bin"));
            CopyTree(Path.Combine(Kit,"agent"),Agent);
            foreach(var part in new[]{"packages","journal","automation"})Directory.CreateDirectory(Path.Combine(Root,part));
            if(replaceClient)File.WriteAllText(pendingFile,c.Id);
            File.WriteAllText(Path.Combine(Root,AgentDefaults.Files.Settings),JsonSerializer.Serialize(new{c.Server,c.Id,c.Token,c.AllowInsecureLab,IncludeProcessNames=false,c.TlsPin}));
        });
        InstallationLog.Write("Регистрация службы F5DeviceOpsService");
        await CreateStationService();
        InstallationLog.Write("Запуск службы F5DeviceOpsService");
        await StartService();
        replacement?.Commit();
        if(agentSid!=null){
            InstallationLog.Write("Настройка запуска Agent в сеансе пользователя");
            try{ProvisionAgent(c,agentSid,replacement?.PreviousId,replaceClient);TryStartManagedAgent();}
            catch(Exception e){return InstallationLog.Error(e,InstallationStatus.AgentSetup);}
        }

        // SSH can take longer than the updater interval. Finish the one-shot probe
        // before registering the scheduled task, even on a partial installation.
        int sshStatus=0;string? sshIssue=null;SshResult sshResult=SshResult.Managed;
        if(sshProfile!=null){
            InstallationLog.Write("Настройка OpenSSH для станции");
            try{
                sshResult=await ManagedSsh.Run(Root,"install",sshIp,sshProfile,CancellationToken.None);
                if(sshResult!=SshResult.Managed)InstallationLog.Write(sshResult==SshResult.Stopped?
                    "Версия SSH проверена. Служба оставлена остановленной.":"Версия SSH проверена. Сохранены существующие настройки доступа.");
            }
            catch(SshSetupException e){sshStatus=e.Code;sshIssue=e.Issue;}
            catch(OperationCanceledException){sshStatus=InstallationStatus.SshSetup;sshIssue="timeout";}
            catch(Exception){sshStatus=InstallationStatus.SshSetup;sshIssue="setup";}
        }
        var policy=sshProfile==null?"not-requested":sshResult!=SshResult.Managed?"unknown":sshStatus==0?"configured":"failed";
        StationPreparationReport? readiness=null;
        try{readiness=await StationPreparation.CaptureInitial(Root,c.Id,policy,CancellationToken.None,sshIssue);}
        catch(Exception e){Trace.TraceWarning("Station preparation: {0}",e.GetType().Name);}
        if(sshProfile!=null&&sshStatus==0&&sshResult==SshResult.Managed&&!StationPreparation.ConfirmsLocalSsh(readiness,sshProfile,Environment.MachineName))
            sshStatus=InstallationStatus.SshEvidence;

        if(releaseKey!=null){
            InstallationLog.Write("Регистрация задачи обновления F5");
            try{await ProvisionInitialUpdater(releaseKey);}
            catch(Exception e){return InstallationLog.Error(e,InstallationStatus.UpdaterSetup);}
        }
        InstallationLog.Write("Ожидание подключения службы");
        for(int i=0;i<30;i++){
            if(Healthy()){
                if(agentSid!=null){
                    TryStartManagedAgent();
                    // Interactive bootstrap always has a logged-in user. On unattended remote
                    // deployment the scheduled Agent may need to wait for the next logon.
                    if(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.BootstrapLog)=="1"){
                        var pending=Path.Combine(AgentEnrollmentRoot,"enrollment.json");
                        for(int attempt=0;attempt<30&&File.Exists(pending);attempt++)await Task.Delay(1000);
                        if(File.Exists(pending))return InstallationLog.Fail(InstallationStatus.AgentSetup,
                            "Служба подключена, но Agent не принял регистрацию за 30 с. Проверьте сеанс Windows и задачу F5DeviceOpsAgent.");
                    }
                }
                if(replaceClient){
                    File.Delete(pendingFile);
                    File.Delete(Path.Combine(Root,"first-install.previous"));
                }
                return sshStatus;
            }
            await Task.Delay(2000);
        }
        return InstallationStatus.Heartbeat;
    }
    static async Task ProvisionInitialUpdater(string key){
        if(Directory.Exists(UpdaterRoot)||ExistingTask(UpdaterTask)!=null)throw new IOException("Updater уже существует");
        var stage=Path.Combine(Root,"updater-install-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            File.WriteAllText(Path.Combine(stage,"release-public.xml"),ReleaseTrust.PublicKey(key));
            File.WriteAllText(Path.Combine(stage,"version.txt"),ReleaseVersion.Current);
            var bin=Path.Combine(stage,"bin");
            CopyTree(Path.Combine(Kit,"updater"),bin);
            if(UpdaterBuild(bin)!=ReleaseVersion.Current)throw new IOException("Версия Updater не совпадает.");
            Directory.Move(stage,UpdaterRoot);
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        await RegisterUpdaterTask();
    }
    static Task RegisterUpdaterTask(){
        if(ExistingTask(UpdaterTask)!=null)throw new InstallationFailure("Задача Updater уже зарегистрирована.");
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        scheduler.Connect();
        dynamic definition=UpdaterDefinition(scheduler);
        scheduler.GetFolder("\\").RegisterTaskDefinition(UpdaterTask,definition,2,"S-1-5-18",null,5,null);
        if(!VerifiedUpdaterTask(true))throw new InstallationFailure("Задача Updater отключена.");
        return Task.CompletedTask;
    }
    static dynamic UpdaterDefinition(dynamic scheduler){
        // Structured action fields avoid schtasks splitting a Program Files path.
        dynamic definition=scheduler.NewTask(0);
        definition.Principal.UserId="S-1-5-18";
        definition.Principal.LogonType=5;
        definition.Principal.RunLevel=1;
        definition.Settings.Enabled=true;
        definition.Settings.MultipleInstances=2;
        definition.Settings.DisallowStartIfOnBatteries=false;
        definition.Settings.StopIfGoingOnBatteries=false;
        dynamic daily=definition.Triggers.Create(2);
        daily.Enabled=true;
        daily.DaysInterval=1;
        daily.StartBoundary=DateTime.Now.AddMinutes(5).ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);
        daily.Repetition.Interval="PT5M";
        daily.Repetition.Duration="P1D";
        dynamic action=definition.Actions.Create(0);
        var bin=Path.Combine(UpdaterRoot,"bin");
        action.Path=Path.Combine(bin,StationFiles.UpdaterExecutable);
        action.WorkingDirectory=bin;
        return definition;
    }
    static void CheckUpdaterDefinition(){
        if(!OperatingSystem.IsWindows())return;
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        scheduler.Connect();
        // Exercise real Windows COM serialization without registering or running a task.
        dynamic task=scheduler.NewTask(0);
        task.XmlText=UpdaterDefinition(scheduler).XmlText;
        dynamic action=task.Actions.Item(1);
        var bin=Path.Combine(UpdaterRoot,"bin");
        if(!IsSystemTaskPrincipal((string)task.Principal.UserId)||(int)task.Principal.LogonType!=5||
           (int)task.Principal.RunLevel!=1||(int)task.Actions.Count!=1||(int)action.Type!=0||
           (string)action.Path!=Path.Combine(bin,StationFiles.UpdaterExecutable)||(string)action.WorkingDirectory!=bin||
           !string.IsNullOrWhiteSpace((string?)action.Arguments)||(string)task.Triggers.Item(1).Repetition.Interval!="PT5M")
            throw new Exception("Invalid Updater schedule");
        Console.WriteLine("PASS: Windows Updater task SID, structured executable, directory and five-minute trigger");
    }
    static void NormalizeUpdaterTask(){
        _=VerifiedUpdaterTask(); // Never modify an unrecognized task.
        dynamic registered=ExistingTask(UpdaterTask)??throw new InstallationFailure("Задача Updater не найдена.");
        dynamic definition=registered.Definition;
        dynamic action=definition.Actions.Item(1);
        var bin=Path.Combine(UpdaterRoot,"bin");var exe=Path.Combine(bin,StationFiles.UpdaterExecutable);
        if((string)action.Path==exe&&(string)action.WorkingDirectory==bin)return;
        action.Path=exe;
        action.WorkingDirectory=bin;
        dynamic folder=TaskFolder();
        folder.RegisterTaskDefinition(UpdaterTask,definition,4,"S-1-5-18",null,5,null);
        _=VerifiedUpdaterTask(true);
    }
    static bool Healthy(){try{using var d=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,StationFiles.ServiceHealth)));var age=DateTimeOffset.UtcNow-d.RootElement.GetProperty("utc").GetDateTimeOffset();return d.RootElement.GetProperty("version").GetString()==ReleaseVersion.Current&&age>=TimeSpan.FromSeconds(-5)&&age<TimeSpan.FromSeconds(45);}catch{return false;}}
    static void RemoveSavedGameApproval(){
        var folder=LocalGameLaunch.ApprovalRoot;
        if(!Directory.Exists(folder))return;
        NoLink(folder);
        var marker=LocalGameLaunch.SavedApproval;
        if(File.Exists(marker)){NoLink(marker);File.Delete(marker);}
        if(!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
    }
    async Task ManageLocalGame(){
        RequireAdmin();CheckNoMigration();NoLink(Agent);
        var marker=LocalGameLaunch.Approval;
        if(File.Exists(marker)){
            NoLink(marker);
            if(!await Confirm("Отозвать локальное разрешение на VODKA и GTA 6? Файлы игры сохранятся. Эталон клуба действует отдельно, им управляет владелец в панели."))return;
            RequireAdmin();CheckNoMigration();
            using var revoke=OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));
            NoLink(Agent);
            if(File.Exists(LocalGameLaunch.LegacyApproval)){
                NoLink(LocalGameLaunch.LegacyApproval);File.Delete(LocalGameLaunch.LegacyApproval);
            }
            RemoveSavedGameApproval();Say("Локальное разрешение отозвано.");return;
        }
        if(LocalGameFiles.Find() is not [var app])throw new IOException("Нужна одна установка VODKA на C или D.");
        using var files=await Task.Run(()=>new LocalGameLaunch.VerifiedFiles(app));
        if(!await Confirm("Разрешить из панели запуск VODKA"+(app.Game!=null?" и GTA 6":"")+" в обычном сеансе Windows? "+
            "Издатель не подтверждён. Разрешайте только проверенные файлы. Путь и содержимое файлов привязаны к этой установке.\n"+
            app.Launcher+"\n"+app.Game+"\nSHA-256 "+files.Digest))return;
        RequireAdmin();CheckNoMigration();NoLink(Agent);
        using var gate=OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));
        if(File.Exists(LocalGameLaunch.LegacyApproval)||!files.Intact())throw new IOException("Комплект изменился. Повторите проверку.");
        var folder=LocalGameLaunch.ApprovalRoot;
        Directory.CreateDirectory(folder);NoLink(folder);Protect(folder,true);
        using var file=new FileStream(LocalGameLaunch.SavedApproval,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        file.Write(System.Text.Encoding.ASCII.GetBytes(files.Digest));file.Flush(true);
        Say("Разрешение сохранено для этой установки. Чтобы отозвать его, откройте этот пункт снова.");
    }
    async Task ManageInstallerTrust(){
        RequireAdmin();CheckNoMigration();
        NoLink(Root);
        var marker=Path.Combine(Root,"allow-central-scenarios");
        bool enabled=File.Exists(marker);
        if(enabled){
            NoLink(marker);
            if(!await Confirm("Отключить получение сценариев установщиков с сервера? Локальные сценарии сохранятся."))return;
        }else{
            var settings=Path.Combine(Root,AgentDefaults.Files.Settings);
            NoLink(settings);
            var station=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(settings,65536),Json);
            if(station==null||!Uri.TryCreate(station.Server,UriKind.Absolute,out var server)||server.Scheme!=Uri.UriSchemeHttps)
                throw new IOException("Для центральных сценариев зарегистрируйте службу на сервере HTTPS.");
            var origin=server.GetLeftPart(UriPartial.Authority);
            if(!await Confirm("Разрешить сценарии G HUB и NVIDIA с "+origin+"? Проверенные установщики запускаются с правами администратора. Шаги применяются только при совпадении SHA-256. Локальный сценарий имеет приоритет."))return;
        }
        using var gate=OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));
        CheckNoMigration();
        if(enabled)File.Delete(marker);
        else{using var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);file.Flush(true);}
        Say(enabled?"Центральные сценарии установщиков отключены.":"Центральные сценарии установщиков разрешены.");
    }
    async Task ReviewAutomation(){RequireAdmin();var q=Path.Combine(Root,"automation");if(!Directory.Exists(q))throw new IOException("Worker не установлен");CheckTree(q);var claims=Directory.EnumerateFiles(q,"*.claimed.json").Concat(File.Exists(Path.Combine(q,"studio.claim"))?new[]{Path.Combine(q,"studio.claim")}:Array.Empty<string>()).ToArray();if(claims.Length==0){Say("Незавершённых записей нет.");return;}
        await Task.Run(StationAgent.CheckReviewClients);
        if(!await Confirm("Проверьте, что все установщики полностью завершены, версии ПО проверены. Перенести незавершённые отметки в архив? Это не подтверждает успешную установку и не повторяет команду."))return;
        using var worker=new FileStream(Path.Combine(q,"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);using var gate=new FileStream(Path.Combine(Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        await Task.Run(StationAgent.CheckReviewClients);
        RequireAdmin();
        CheckTree(q);
        if(Directory.EnumerateFiles(q,"*.request.json").Any())throw new IOException("Есть ожидающее задание. Дождитесь его завершения.");var archive=Path.Combine(q,"reviewed",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(archive);foreach(var path in claims)if(File.Exists(path))File.Move(path,Path.Combine(archive,Path.GetFileName(path)));File.Delete(Path.Combine(q,"ready.json"));Say("Отметки перенесены в архив. Запустите Worker вручную для нового задания.");return;
    }
    static async Task ConfigureServiceRecovery(){
        // SCM restarts on unexpected termination, never on a planned clean stop. Limit consecutive attempts.
        await Run("sc.exe","failure",ServiceName,"reset=","86400","actions=","restart/5000/restart/30000/none/0");
        await Run("sc.exe","failureflag",ServiceName,"1");
    }
    async Task EnableServiceStartup(){RequireAdmin();if(!await Confirm("Включить автозапуск F5 и до двух попыток восстановления при аварийном завершении службы?"))return;await Run("sc.exe","config",ServiceName,"start=","auto");await ConfigureServiceRecovery();Say(await Run("sc.exe","qc",ServiceName));Say(await Run("sc.exe","qfailure",ServiceName));}
    async Task Diagnose(){foreach(var x in new[]{("Служба",Path.Combine(Root,"bin")),("Агент",Agent)}){try{Say(x.Item1+": "+AssemblyName.GetAssemblyName(Path.Combine(x.Item2,"F5.Shared.dll")).Version?.ToString(3));}catch{Say(x.Item1+": версия недоступна");}}try{Say(await Run("sc.exe","query",ServiceName));Say(await Run("sc.exe","qc",ServiceName));Say(await Run("sc.exe","qfailure",ServiceName));Say(await Run("sc.exe","qfailureflag",ServiceName));}catch(Exception e){Say(e.Message);}Say("Миграция: "+(File.Exists(Path.Combine(Root,"migration.json"))?"есть журнал восстановления":"нет"));Say("Обновление: "+(File.Exists(Path.Combine(Root,"updater","transaction.json"))?"есть незавершённая транзакция":"нет"));Say("Связь: "+(Healthy()?"свежий":"нет / недоступен"));Say("Агент: "+Process.GetProcessesByName("F5.Agent").Count(p=>p.Id!=Environment.ProcessId)+"; Worker: "+Process.GetProcessesByName("F5.Automation").Length);}
    static bool RunningOther(string name){
        var running=Process.GetProcessesByName(name);
        try{return running.Any(p=>p.Id!=Environment.ProcessId);}
        finally{foreach(var process in running)process.Dispose();}
    }
    static bool WorkerBusy(){
        if(RunningOther("F5.Setup")||RunningOther("F5.ControlCenter")||RunningOther("F5.Automation"))return true;
        var q=Path.Combine(Root,"automation");
        return Directory.Exists(q)&&Directory.EnumerateFiles(q).Any(f=>f.EndsWith(".request.json")||f.EndsWith(".claimed.json")||Path.GetFileName(f)=="studio.claim");
    }
    static bool Idle()=>!StationAgent.Running()&&!WorkerBusy();
    static void RequireExternalKit(){if(Path.GetFullPath(Self).StartsWith(Agent+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Для ремонта или удаления откройте F5 Agent из доверенного установочного комплекта этой версии и закройте установленный агент.");}
    static bool IsStopped(){using var sc=new System.ServiceProcess.ServiceController(ServiceName);return sc.Status==System.ServiceProcess.ServiceControllerStatus.Stopped;}
    static async Task StopService(){using var sc=new System.ServiceProcess.ServiceController(ServiceName);if(sc.Status!=System.ServiceProcess.ServiceControllerStatus.Stopped){sc.Stop();await Task.Run(()=>sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(30)));}}
    static void CheckTree(string path){NoLink(path);foreach(var f in Directory.EnumerateFiles(path))NoLink(f);foreach(var d in Directory.EnumerateDirectories(path))CheckTree(d);}
    async Task Remove(){RequireAdmin();RequireExternalKit();CheckNoMigration();if(ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)throw new IOException("Сначала завершите автоматическое самообновление Updater; задача восстановления ещё зарегистрирована.");if(File.Exists(UpdaterRepairMarker))throw new IOException("Сначала восстановите прерванную замену Updater.");if(!Directory.Exists(Root)||!Directory.Exists(Agent))throw new IOException("Не найдена полная установка F5; требуется диагностика.");CheckTree(Root);CheckTree(Agent);if(!File.Exists(Path.Combine(Root,AgentDefaults.Files.Settings))||!File.Exists(Path.Combine(Agent,StationFiles.AgentExecutable)))throw new IOException("Не подтверждены каталоги F5");if(!Idle()||!await Confirm("Закройте агент и Worker, убедитесь в отсутствии заданий. Удалить службу, задачу обновления и каталоги F5 (включая настройки службы, сценарии и журналы)? MSI Center, G HUB, NVIDIA и сервер не затрагиваются."))return;var up=Path.Combine(Root,"updater");if(File.Exists(Path.Combine(up,"transaction.json")))throw new IOException("Незавершённое обновление");
        FileStream? updaterLock=null;FileStream? gate=null;try{if(Directory.Exists(up)){await Run("schtasks.exe","/Change","/TN","F5DeviceOpsUpdater","/Disable");updaterLock=new FileStream(Path.Combine(up,"run.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}gate=new FileStream(Path.Combine(Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);if(!Idle())throw new IOException("Обнаружены активные компоненты");await StopService();if(!IsStopped())throw new IOException("Служба не остановилась");if(Directory.Exists(up))await Run("schtasks.exe","/Delete","/TN","F5DeviceOpsUpdater","/F");RemoveManagedAgent();RemoveWorkerStartup();await Run("sc.exe","delete",ServiceName);}finally{gate?.Dispose();updaterLock?.Dispose();}CheckTree(Root);CheckTree(Agent);RemoveSavedGameApproval();Directory.Delete(Root,true);Directory.Delete(Agent,true);Say("Клиентские файлы и служба удалены. Очистите настройки в обычном пользовательском сеансе и отзовите регистрацию на сайте.");}
    async Task RemoveUser(){NormalOnly();if(Process.GetProcessesByName("F5.Agent").Count(p=>p.Id!=Environment.ProcessId)!=0)throw new IOException("Сначала закройте агент");if(!await Confirm("Удалить настройки, токен, журнал и автозапуск агента только текущего пользователя?"))return;var path=Path.Combine(Local,"agent");if(Directory.Exists(path))CheckTree(path);using(var k=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true))k?.DeleteValue("F5DeviceOps",false);if(Directory.Exists(path))Directory.Delete(path,true);Say("Настройки текущего пользователя удалены.");return;}
    static string SigningFolder=>Path.Combine(Local,"release-signing");
    static string SigningKey=>Path.Combine(SigningFolder,"release-private.key");
    async Task CreateReleaseKey(){NormalOnly();if(File.Exists(SigningKey))throw new IOException("Ключ уже существует; не заменяю его");var save=await Ui.Save(this,"Открытый ключ (*.xml)|*.xml","f5-release-public.xml");if(save==null)return;if(!await Confirm("Создать ключ RSA 3072? Закрытый ключ останется в защищённом профиле текущего администратора выпуска, открытый будет экспортирован."))return;
        Directory.CreateDirectory(SigningFolder);NoLink(SigningFolder);using var identity=WindowsIdentity.GetCurrent();var sid=identity.User??throw new IOException("Неизвестный SID");var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);acl.SetOwner(sid);acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));new DirectoryInfo(SigningFolder).SetAccessControl(acl);
        using var rsa=RSA.Create(3072);using(var fs=new FileStream(SigningKey,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var w=new StreamWriter(fs))w.Write(rsa.ToXmlString(true));File.WriteAllText(save,rsa.ToXmlString(false));Say("Открытый ключ экспортирован. SHA-256: "+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(save))));return;
    }
    async Task PublishRelease(bool managed){if(managed)RequireAdmin();else NormalOnly();if(!File.Exists(SigningKey))throw new IOException("Сначала создайте ключ выпуска");var releases=managed?Path.Combine(ManagedServerSettings.Root,"data","releases"):Path.Combine(Local,"server","releases");if(!Directory.Exists(releases))throw new IOException("Сначала запустите локальный сервер");var version=ReleaseVersion.Current;var dest=Path.Combine(releases,version);if(Directory.Exists(dest))throw new IOException("Релиз этой версии уже опубликован; нужен новый номер версии");if(!await Confirm("Подписать комплект "+version+" и разместить в каталоге локального сервера? Используйте только проверенную сборку."))return;
        await Task.Run(()=>{var stage=Path.Combine(releases,".stage-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);try{var archive=Path.Combine(stage,"bundle.zip");using(var z=System.IO.Compression.ZipFile.Open(archive,System.IO.Compression.ZipArchiveMode.Create)){void AddDirectory(string source,string prefix){NoLink(source);foreach(var f in Directory.EnumerateFiles(source)){NoLink(f);System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z,f,prefix+"/"+Path.GetFileName(f));}foreach(var d in Directory.EnumerateDirectories(source))AddDirectory(d,prefix+"/"+Path.GetFileName(d));}foreach(var part in new[]{"agent","service"}){var dir=Path.Combine(Kit,part);if(!File.Exists(Path.Combine(dir,"F5."+part+".exe"))||AssemblyName.GetAssemblyName(Path.Combine(dir,"F5.Shared.dll")).Version?.ToString(3)!=version)throw new IOException("Неполная сборка: "+part);AddDirectory(dir,part);}}
            var size=new FileInfo(archive).Length;if(size>1073741824)throw new IOException("Архив превышает лимит");string hash;using(var f=File.OpenRead(archive))hash=Convert.ToHexString(SHA256.HashData(f));var manifest=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,version,architecture="win-x64",size,sha256=hash,components=new[]{"agent","service"}});using var rsa=RSA.Create();rsa.FromXmlString(File.ReadAllText(SigningKey));if(rsa.KeySize<3072||rsa.KeySize>4096)throw new IOException("Некорректный ключ");File.WriteAllBytes(Path.Combine(stage,"manifest.json"),manifest);File.WriteAllBytes(Path.Combine(stage,"manifest.sig"),rsa.SignData(manifest,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            // Publish the separate reference from the same trusted installer kit.
            var updater=Path.Combine(Kit,"updater");NoLink(updater);
            var updaterExe=Path.Combine(updater,StationFiles.UpdaterExecutable);var updaterDll=Path.Combine(updater,"F5.Updater.dll");
            NoLink(updaterExe);NoLink(updaterDll);
            var metadata=AssemblyName.GetAssemblyName(updaterDll);
            if(metadata.Name!="F5.Updater"||metadata.Version?.ToString(3)!=version)throw new IOException("Версия Updater не соответствует выпуску");
            string updaterHash;using(var input=new FileStream(updaterExe,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(input.Length is <64 or >268435456)throw new IOException("Некорректный размер Updater");
                using var pe=new BinaryReader(input,System.Text.Encoding.UTF8,true);
                if(pe.ReadUInt16()!=0x5a4d)throw new IOException("Некорректный PE Updater");
                input.Position=0x3c;var offset=pe.ReadInt32();
                if(offset<64||offset>input.Length-6)throw new IOException("Некорректный заголовок Updater");
                input.Position=offset;if(pe.ReadUInt32()!=0x4550||pe.ReadUInt16()!=0x8664)throw new IOException("Требуется Updater x64");
                input.Position=0;updaterHash=Convert.ToHexString(SHA256.HashData(input));
            }
            var reference=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,purpose="f5-updater-exe-reference",version,architecture="win-x64",sha256=updaterHash});
            File.WriteAllBytes(Path.Combine(stage,"updater-reference.json"),reference);
            File.WriteAllBytes(Path.Combine(stage,"updater-reference.sig"),rsa.SignData(reference,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            Directory.Move(stage,dest);
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}});Say("Релиз опубликован в локальном каталоге. Назначьте его выбранным ПК через сайт.");
    }
    async Task EnableUpdater(){RequireAdmin();CheckNoMigration();if(!Healthy())throw new IOException("Сначала подтвердите связь текущей службы");var dir=Path.Combine(Root,"updater");var source=Path.Combine(Kit,"updater");if(!File.Exists(Path.Combine(source,StationFiles.UpdaterExecutable))||AssemblyName.GetAssemblyName(Path.Combine(source,"F5.Shared.dll")).Version?.ToString(3)!=ReleaseVersion.Current)throw new IOException("Неполный комплект Updater");CheckTree(source);NoLink(Root);var existing=Directory.Exists(dir);if(existing){CheckTree(dir);if(File.Exists(Path.Combine(dir,"transaction.json")))throw new IOException("Завершите прежнюю транзакцию");if(Directory.Exists(Path.Combine(dir,"bin")))throw new IOException("Нативный Updater уже установлен");if(!await Confirm("Заменить прежний Updater на C# с сохранением доверенного ключа?"))return;await Run("schtasks.exe","/Change","/TN","F5DeviceOpsUpdater","/Disable");}else{var file=await Pick("Открытый ключ RSA (*.xml)|*.xml");if(file==null)return;var raw=File.ReadAllText(file);using var rsa=RSA.Create();rsa.FromXmlString(raw);if(rsa.KeySize<3072||System.Xml.Linq.XDocument.Parse(raw).Root?.Elements().Any(x=>x.Name.LocalName is not ("Modulus" or "Exponent"))!=false)throw new InvalidDataException("Требуется открытый RSA XML ≥ 3072 бит");var fingerprint=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));if(!await Confirm("Сверьте отпечаток ключа с доверенным источником:\n"+fingerprint+"\nРазрешить подписанные обновления?"))return;Directory.CreateDirectory(dir);File.WriteAllText(Path.Combine(dir,"release-public.xml"),raw);File.WriteAllText(Path.Combine(dir,"version.txt"),ReleaseVersion.Current);}
        using var runLock=new FileStream(Path.Combine(dir,"run.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);var bin=Path.Combine(dir,"bin");CopyTree(source,bin);var task="\""+Path.Combine(bin,StationFiles.UpdaterExecutable)+"\"";try{await Run("schtasks.exe","/Create","/TN","F5DeviceOpsUpdater","/TR",task,"/SC","MINUTE","/MO","5","/RU","SYSTEM","/RL","HIGHEST","/F");}catch{Directory.Delete(bin,true);throw;}File.Delete(Path.Combine(dir,"Apply-Release.ps1"));Say("Нативный C# Updater настроен. Запуск через планировщик задач без BAT/PowerShell.");
    }
}
