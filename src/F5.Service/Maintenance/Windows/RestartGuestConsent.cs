using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>Диалог в физическом сеансе Windows через WTS. Не считает вход Windows доказательством платной сессии.</summary>
internal static class RestartGuestConsent {
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true,EntryPoint="WTSQuerySessionInformationW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool WTSQuerySessionInformation(IntPtr server,uint session,int info,out IntPtr buffer,out uint bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true,EntryPoint="WTSSendMessageW")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool WTSSendMessage(IntPtr server,uint session,string title,uint titleBytes,string message,uint messageBytes,uint style,uint timeout,out uint response,[MarshalAs(UnmanagedType.Bool)]bool wait);
    static string Response(uint response)=>response switch{6=>"accepted",7=>"refused",32000=>"timeout",_=>"unavailable"};
    internal static bool Allows(string mode,string decision)=>mode=="ask"?decision is "accepted" or "no-user":mode=="urgent"&&(decision is "warned" or "warning-unavailable" or "no-user");
    internal static string Label(string? decision)=>decision switch{
        "silent"=>"без уведомления по запросу администратора",
        "accepted"=>"Гость подтвердил перезагрузку","refused"=>"Гость отказался","timeout"=>"Гость не ответил",
        "no-user"=>"Пользователь физической консоли не обнаружен","warned"=>"Срочное предупреждение отправлено",
        "warning-unavailable"=>"Срочная перезагрузка: предупреждение не подтверждено","unavailable"=>"Диалог гостя недоступен",_=>"Результат согласования неизвестен"};
    internal static Task<string> Ask(string? mode,string kind)=>Task.Run(()=>{
        var urgent=mode=="urgent";
        string unavailable=urgent?"warning-unavailable":"unavailable";
        if(mode is not ("ask" or "urgent")||!OperatingSystem.IsWindows())return unavailable;
        try{
            var session=WTSGetActiveConsoleSessionId();
            if(session==uint.MaxValue||session==0)return unavailable;
            if(!WTSQuerySessionInformation(IntPtr.Zero,session,5,out var buffer,out var bytes))return unavailable;
            string? user;
            try{user=bytes>=2?Marshal.PtrToStringUni(buffer):null;}finally{if(buffer!=IntPtr.Zero)WTSFreeMemory(buffer);}
            if(string.IsNullOrEmpty(user))return WTSGetActiveConsoleSessionId()==session?"no-user":unavailable;
            var action=kind==CommandId.RestartFirmware?"перезагрузку в настройки UEFI":"перезагрузку компьютера";
            var title="F5 DeviceOps";
            var message=urgent?"Администратор выполняет срочную "+action+". Сохраните работу. После закрытия сообщения или через 10 секунд будет отправлен запрос Windows."
                :"Администратор запрашивает "+action+". Это может прервать вашу игру. Сохраните работу. Разрешить перезагрузку сейчас? (30 секунд; без ответа запрос отменяется.)";
            uint style=urgent?0x40030u:0x40134u; // OK / YES-NO, warning, default No, topmost.
            if(!WTSSendMessage(IntPtr.Zero,session,title,(uint)Encoding.Unicode.GetByteCount(title),message,(uint)Encoding.Unicode.GetByteCount(message),style,urgent?10u:30u,out var response,true))return unavailable;
            if(WTSGetActiveConsoleSessionId()!=session)return unavailable;
            return urgent?"warned":Response(response);
        }catch{return unavailable;}
    });
    internal static void SelfTest(){
        if(!Allows("ask",Response(6))||Allows("ask",Response(7))||Allows("ask",Response(32000))||Allows("ask","unavailable")||
            !Allows("ask","no-user")||!Allows("urgent","warning-unavailable")||!Allows("urgent","warned")||Allows("other","accepted"))
            throw new Exception("Restart guest consent policy");
    }
}
