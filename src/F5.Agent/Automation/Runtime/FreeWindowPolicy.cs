using F5.Shared;
using FlaUI.Core.AutomationElements;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F5.AgentInternal.Automation;

// A recorder can run elevated for signed installers. The multi-window mode must
// never inherit that permission to inspect an administrator's windows.
internal static class FreeWindowPolicy {
    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int information,out int value,int size,out int bytes);

    internal static bool Allowed(Process process)=>Allowed(process,out _);
    internal static bool Allowed(Process process,out bool elevatedWindow){
        elevatedWindow=false;
        const int TokenElevation=20;
        const uint QueryLimitedInformation=0x1000,TokenQuery=8;
        try{
            using var self=Process.GetCurrentProcess();
            if(process.Id==self.Id||self.SessionId==0||process.SessionId!=self.SessionId||
               !RecordingProtocol.AllowedApplication(process.ProcessName)||process.HasExited)return false;
            using var handle=OpenProcess(QueryLimitedInformation,false,process.Id);
            if(handle.IsInvalid||!OpenProcessToken(handle,TokenQuery,out var token))return false;
            using(token){
                if(!GetTokenInformation(token,TokenElevation,out var elevated,sizeof(int),out var bytes)||bytes!=sizeof(int))return false;
                elevatedWindow=elevated!=0;
                return !elevatedWindow&&!process.HasExited;
            }
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException){
            return false;
        }
    }

    static readonly string[] sensitive=[
        "credential","password","windows security","sign in","sign-in","log in","login","authentication","authentication code",
        "безопасность windows","парол","учётные данные","учетные данные","вход в","войти","авторизац","аутентификац"
    ];
    internal static bool Sensitive(string? value)=>value!=null&&sensitive.Any(word=>value.Contains(word,StringComparison.OrdinalIgnoreCase));

    internal static bool SafeRoot(AutomationElement root,int owner){
        // Titles are checked locally only. Query the password flag, never the
        // contents of an input field, including in browser and embedded forms.
        if(root.Properties.ProcessId.ValueOrDefault!=owner||root.Properties.IsPassword.ValueOrDefault||
           Sensitive(root.Properties.ClassName.ValueOrDefault)||Sensitive(root.Properties.Name.ValueOrDefault))return false;
        return root.FindFirstDescendant(root.Automation.PropertyLibrary.Element.IsPassword.GetCondition(true))==null;
    }
}
