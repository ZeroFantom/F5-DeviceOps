using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

/// <summary>Согласует между агентом и службой поддерживаемые сценарии и издателей приложений.</summary>
public static class ManagedClientIdentity
{
    /// <summary>Варианты имени издателя стабильной версии Discord.</summary>
    public static string[] DiscordPublishers => ["Discord Inc.","Discord Inc","Discord, Inc."];

    /// <summary>Только эти действия агента работают с окнами обычного пользователя через FlaUI.</summary>
    public static string? ForLighting(string kind) => kind switch
    {
        CommandId.RgbSetupGhub or CommandId.RgbMouse => "ghub",
        CommandId.RgbSetupMsi or CommandId.RgbPc or MaintenanceJobs.MsiBoard or MaintenanceJobs.MsiRam
            or MaintenanceJobs.MsiBoth or OpenRgbMachine.Board or OpenRgbMachine.Ram or OpenRgbMachine.Both => "msi",
        _ => null
    };

    /// <summary>Базовые имена клиентов, чьи окна используются в сценарии. Не дают права закрывать процесс.</summary>
    public static string[] WindowsFor(string key) => key switch
    {
        "ghub" => ["lghub"],
        "msi" => ["MSI Center", "MSICenter", "DCv2"],
        "nvidia-app" => ["NVIDIA App"],
        _ => []
    };

    /// <summary>Процессы, способные удерживать клиент в трее без активного основного окна.</summary>
    public static string[] TrayFor(string key) => key == "ghub" ? ["lghub_system_tray", "lghub_agent"] : [];

    /// <summary>Путь известного дистрибутива в одном из каталогов Program Files.</summary>
    public static string? UtilityPath(string key, string root) => !Path.IsPathFullyQualified(root) ? null : key switch
    {
        "ghub" => Path.Combine(root, "LGHUB", "lghub.exe"),
        "msi" => Path.Combine(root, "MSI", "MSI Center", "MSI Center.exe"),
        "nvidia-app" => Path.Combine(root, "NVIDIA Corporation", "NVIDIA App", "CEF", "NVIDIA App.exe"),
        _ => null
    };

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct TrustFile { public int Size; public string Path; public IntPtr File,KnownSubject; }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public int Size; public IntPtr Policy,Sip; public int Ui,Revocation,Choice;
        public IntPtr File; public int StateAction; public IntPtr State,Url;
        public int Flags,Context; public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,int index,bool counterSigner,int counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,int index);
    [StructLayout(LayoutKind.Sequential)] struct ProviderCertHeader { public int Size; public IntPtr Certificate; }

    /// <summary>Проверяет листовой сертификат цепочки, фактически проверенной Windows, без сети и диалогов.</summary>
    public static bool Signed(string path,string kind)
    {
        if (!OperatingSystem.IsWindows()) return false;
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var verify=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file=new TrustFile{Size=Marshal.SizeOf<TrustFile>(),Path=path,File=locked.SafeFileHandle.DangerousGetHandle()};
        var data=new TrustData{Size=Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,Flags=0x1000,StateAction=1,File=Marshal.AllocHGlobal(file.Size)};
        bool initialized=false;
        try{
            Marshal.StructureToPtr(file,data.File,false);
            initialized=true;
            if(WinVerifyTrust(new IntPtr(-1),ref verify,ref data)!=0||data.State==IntPtr.Zero)return false;
            // Use the leaf of the chain Windows actually validated, even for dual-signed files.
            var provider=WTHelperProvDataFromStateData(data.State);
            if(provider==IntPtr.Zero)return false;
            var chain=WTHelperGetProvSignerFromChain(provider,0,false,0);
            if(chain==IntPtr.Zero)return false;
            var cert=WTHelperGetProvCertFromChain(chain,0);
            if(cert==IntPtr.Zero)return false;
            var header=Marshal.PtrToStructure<ProviderCertHeader>(cert);
            if(header.Size<Marshal.SizeOf<ProviderCertHeader>()||header.Certificate==IntPtr.Zero)return false;
            using var signer=new X509Certificate2(header.Certificate);
            var name=signer.GetNameInfo(X509NameType.SimpleName,false);
            string[] known=kind switch {
                "ghub"=>["Logitech Inc","Logitech Inc.","Logitech, Inc.","Logitech Europe S.A."],
                "msi"=>["MICRO-STAR INTERNATIONAL CO., LTD.","MICRO-STAR INTERNATIONAL CO., LTD"],
                "nvidia-app"=>["NVIDIA Corporation"],
                "discord"=>DiscordPublishers,
                RobloxLaunch.Command=>[RobloxLaunch.Publisher],
                _=>LauncherWorkflow.Find(kind)?.Publishers??[]
            };
            return known.Contains(name,StringComparer.OrdinalIgnoreCase);
        }finally{
            if(data.State!=IntPtr.Zero){
                data.StateAction=2;
                WinVerifyTrust(new IntPtr(-1),ref verify,ref data);
            }
            if(initialized)Marshal.DestroyStructure<TrustFile>(data.File);
            Marshal.FreeHGlobal(data.File);
        }
    }
}
