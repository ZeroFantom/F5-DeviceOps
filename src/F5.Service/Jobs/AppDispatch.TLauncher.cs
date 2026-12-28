using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;

internal static partial class AppDispatch {
    /// <summary>Дополняет проверку гостевого starter сведениями об общей установке. Служба не открывает каталоги профиля гостя.</summary>
    internal static string TLauncherDiagnostic(string starterSummary){
        string installation;
        try{
            var component=LauncherInventory.Collect().Single(item=>item.Key=="tlauncher");
            installation=TLauncherInstallation(component,path=>
                SoftwareInventory.InventoryPath(path,false)&&ManagedClientIdentity.Signed(path,"tlauncher"));
        }catch(Exception e) when(e is not OutOfMemoryException){
            installation="Общую установку и подпись EXE проверить не удалось. Обновите опись.";
        }
        bool? java;
        try{java=ConsoleJava();}
        catch(Exception e) when(e is not OutOfMemoryException){java=null;}
        return string.Join(" ",starterSummary,installation,JavaObservation(java),
            "Версия Java-клиента не подтверждена. Версию EXE или запись Windows нельзя использовать для переустановки.");
    }

    static string TLauncherInstallation(InstalledComponent product,Func<string,bool> signed){
        if(product.InstallDrive=="ambiguous")
            return "В описи несколько установок. Выберите одну на ПК и обновите опись. Подпись не проверялась.";
        if(product.State!="installed")return "Общая установка не найдена. Проверьте клиент в профиле гостя.";
        if(product.InstallPath is not {} path||!LauncherLocation.PublicPath(product.InstallDrive,path)||
            !path.EndsWith(@"\TLauncher.exe",StringComparison.OrdinalIgnoreCase))
            return "Единственная общая установка на C или D не подтверждена. Подпись не проверялась.";
        return signed(path)
            ?"В описи один общий EXE. Подпись издателя TLauncher подтверждена."
            :"В описи один общий EXE. Подпись издателя не подтверждена. Проверьте файл на ПК.";
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern uint WTSGetActiveConsoleSessionId();

    /// <summary>Только наличие java или javaw в текущей физической консоли. Не читает аргументы и не связывает Java с конкретным клиентом.</summary>
    static bool? ConsoleJava(){
        var session=WTSGetActiveConsoleSessionId();
        if(session is 0 or uint.MaxValue)return null;
        var seen=false;
        foreach(var name in new[]{"java","javaw"}){
            var processes=Process.GetProcessesByName(name);
            try{seen|=processes.Any(p=>p.SessionId==session&&!p.HasExited);}
            finally{foreach(var p in processes)p.Dispose();}
        }
        return WTSGetActiveConsoleSessionId()==session?seen:null;
    }

    static string JavaObservation(bool? java)=>java switch{
        true=>"В сеансе консоли работает Java. Связь с TLauncher не подтверждена.",
        false=>"В сеансе консоли процессы java и javaw не обнаружены.",
        null=>"Занятость Java в сеансе консоли не проверена."
    };

    internal static void TLauncherDiagnosticSelfTest(){
        var item=new InstalledComponent("tlauncher","installed","1.268",null,null,null,"D:",@"D:\Games\TLauncher\TLauncher.exe");
        foreach(var invalid in new[]{item with{InstallDrive="ambiguous"},item with{State="not-detected"},
            item with{InstallPath=@"D:\Users\Guest\TLauncher.exe"},item with{InstallPath=@"D:\Games\unknown.exe"},
            item with{InstallPath=null},item with{InstallDrive="E:"}}){
            var message=TLauncherInstallation(invalid,_=>throw new InvalidOperationException("Unexpected publisher check"));
            if(message.Contains("1.268")||message.Contains('\\'))throw new Exception("Private path or wrapper version reported");
        }
        if(!TLauncherInstallation(item,_=>true).Contains("TLauncher подтверждена")||
           !TLauncherInstallation(item,_=>false).Contains("не подтверждена")||
           !JavaObservation(true).Contains("Связь с TLauncher не подтверждена")||
           JavaObservation(false)==JavaObservation(null))throw new Exception("TLauncher observation classification");
    }
}
