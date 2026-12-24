using System.Diagnostics;
using System.Security.Principal;

/// <summary>Локальная подготовка штатного OpenSSH Client средствами Windows; не доступна через HTTP.</summary>
/// <remarks>Не устанавливает SSH Server, не меняет firewall, не выполняет перезагрузку.</remarks>
internal static class OpenSshClientSetup
{
    internal static string State()
    {
        if(LinuxServerPackage.Bundled)return LinuxServer.OpenSshAvailable?"ready":"missing";
        if(!OperatingSystem.IsWindows())return "unsupported";
        try
        {
            var root=Path.Combine(Environment.SystemDirectory,"OpenSSH");
            return File.Exists(Path.Combine(root,"ssh.exe"))&&File.Exists(Path.Combine(root,"ssh-keygen.exe"))?"ready":"missing";
        }
        catch{return "unknown";}
    }

    internal static int Outcome(int exitCode,string state)=>
        exitCode==3010?3010:exitCode==0&&state=="ready"?0:1;

    /// <summary>Интерактивный запуск из меню Пуск запрашивает UAC; установщик уже имеет права.</summary>
    internal static async Task<int> Run(bool interactive)
    {
        try
        {
            if(!OperatingSystem.IsWindows()){Console.WriteLine("Нужна Windows.");return 1;}
            if(State()=="ready"){Console.WriteLine("OpenSSH Client уже доступен.");return 0;}
            int result;
            using var identity=WindowsIdentity.GetCurrent();
            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                if(!interactive){Console.WriteLine("Требуются права Windows администратора.");return 1;}
                var exe=Environment.ProcessPath;
                if(exe==null||!Path.GetFileName(exe).Equals("F5.Server.exe",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Run the installed F5 Server");
                using var child=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,Verb="runas",Arguments="--prepare-openssh-client"})??throw new IOException();
                await child.WaitForExitAsync();result=child.ExitCode;
            }
            else
            {
                var dism=Path.Combine(Environment.SystemDirectory,"dism.exe");
                if(!File.Exists(dism))throw new IOException("Windows servicing unavailable");
                var start=new ProcessStartInfo(dism){UseShellExecute=false};
                foreach(var arg in new[]{"/Online","/Add-Capability","/CapabilityName:OpenSSH.Client~~~~0.0.1.0","/NoRestart","/Quiet"})start.ArgumentList.Add(arg);
                Console.WriteLine("Подготовка OpenSSH Client средствами Windows. Перезагрузка не выполняется.");
                using var process=Process.Start(start)??throw new IOException();
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));
                try{await process.WaitForExitAsync(deadline.Token);}
                catch(OperationCanceledException)
                {
                    Console.WriteLine("Windows servicing ещё не подтвердил завершение. Не запускайте повторно до проверки состояния Windows.");
                    return 2;
                }
                result=Outcome(process.ExitCode,State());
            }
            Console.WriteLine(result switch{
                0=>"OpenSSH Client доступен. Обновите состояние в веб-панели.",
                3010=>"Windows требует перезагрузку. Выполните её в согласованное окно обслуживания.",
                2=>"Завершение Windows servicing не подтверждено. Не повторяйте установку до проверки.",
                _=>"Установка не подтверждена. Проверьте доступ Windows к источнику компонентов и обновлениям."
            });
            return result;
        }
        catch(Exception e){Console.WriteLine("Подготовка OpenSSH Client не подтверждена: "+e.GetType().Name);return 1;}
        finally
        {
            if(interactive&&!Console.IsInputRedirected){Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");Console.ReadLine();}
        }
    }

    internal static void SelfTest()
    {
        if(Outcome(0,"ready")!=0||Outcome(0,"missing")!=1||Outcome(5,"ready")!=1||Outcome(3010,"ready")!=3010||Outcome(3010,"missing")!=3010)
            throw new InvalidOperationException("OpenSSH installation outcome contract failed");
    }
}
