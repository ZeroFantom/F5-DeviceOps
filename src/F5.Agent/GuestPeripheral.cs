using System.Globalization;
using System.Runtime.InteropServices;
using F5.Shared;
namespace F5.AgentInternal;
internal static class GuestPeripheral {
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool ReadParameter(uint action,uint param,out int value,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool WriteParameter(uint action,uint param,IntPtr value,uint flags);
    static int? ReadSpeed()=>ReadParameter(0x70,0,out int n,0)&&n is >=1 and <=20?n:null;
    // No SPIF_UPDATEINIFILE: temporary setting, not a persistent guest profile.
    static bool WriteSpeed(int n)=>WriteParameter(0x71,0,new IntPtr(n),0);
    static int? Number(string? value,int min,int max)=>int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>=min&&n<=max?n:null;
    internal static GuestActionResult Pointer(GuestAction action,Func<bool> allowed,Func<int?> read,Func<int,bool> write){
        if(!allowed())return new(false,GuestMcp.Denied);
        int? before=read();if(before is not (>=1 and <=20))return new(false,"Скорость указателя не подтверждена.");
        if(action.Name==GuestPlanner.PointerCheck&&action.Value==null)return new(true,"Скорость указателя Windows: "+before+" из 20. Это не аппаратный DPI.");
        if(action.Name!=GuestPlanner.PointerSet||Number(action.Value,1,20) is not {} target)return new(false,GuestMcp.Denied);
        if(!allowed()||read()!=before||!allowed())return new(false,"Настройка изменилась или разрешение отозвано. Повторите запрос.");
        if(before==target)return new(true,"Скорость указателя уже "+target+" из 20.");
        if(!write(target)||read()!=target)return new(false,"Изменение не подтверждено; автоматического повтора не было.");
        return new(true,"Скорость указателя Windows: "+before+" → "+target+" из 20. Аппаратный DPI не изменён. Игры с raw input могут не использовать эту настройку.");
    }
    static string Controllers(RgbWatch watch){
        return string.Join("; ",watch.Processes.Select(p=>p.Key+": "+(p.State=="observed"?"запущен":p.State=="not-observed"?"не обнаружен":"неизвестно")));
    }
    internal static async Task<GuestActionResult> Run(GuestAction action,Func<bool> allowed,CancellationToken ct){
        bool Guard()=>!ct.IsCancellationRequested&&allowed()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning();
        try{
            if(!Guard()||!GuestPlanner.IsPeripheral(action.Name))return new(false,GuestMcp.Denied);
            if(action.Name is GuestPlanner.PointerCheck or GuestPlanner.PointerSet)return Pointer(action,Guard,ReadSpeed,WriteSpeed);
            if(action.Name==GuestPlanner.RgbCheck&&action.Value==null){
                var watch=RgbLocal.Observe();if(!Guard())return new(false,GuestMcp.Denied);
                var count=watch.Processes.Count(p=>p.State=="observed");
                return new(true,Controllers(watch)+". "+(count>1?"Обнаружены несколько контроллеров; возможен конфликт.":"Обнаружение процесса не подтверждает управление устройствами.")+" Настройки не изменены.");
            }
            if(action.Name==GuestPlanner.RgbBrightness&&Number(action.Value,0,100) is {} brightness){
                var message=await RgbLocal.Signal("brightness",brightness,Guard,ct);
                return new(true,message);
            }
            return new(false,GuestMcp.Denied);
        }catch(OperationCanceledException){throw;}catch{return new(false,"Не удалось подтвердить действие. Проверьте подключение устройства и обратитесь к администратору.");}
    }
    internal static void SelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest peripheral contract failed");}
        int speed=10,writes=0;
        int? Read()=>speed;bool Write(int n){writes++;speed=n;return true;}
        GuestAction set=new(GuestPlanner.PointerSet,"12","");
        Assert(Pointer(new(GuestPlanner.PointerCheck,null,""),()=>true,Read,Write).Ok&&writes==0);
        Assert(Pointer(set,()=>true,Read,Write).Ok&&speed==12&&writes==1);
        Assert(!Pointer(set with{Value="21"},()=>true,Read,Write).Ok&&writes==1);
        Assert(!Pointer(set,()=>false,Read,Write).Ok&&writes==1);
        int checks=0;Assert(!Pointer(set with{Value="8"},()=>++checks<3,Read,Write).Ok&&writes==1);
        Assert(!Pointer(set with{Value="8"},()=>true,Read,_=>true).Ok&&speed==12);
        Assert(!Pointer(set,()=>true,()=>null,Write).Ok&&writes==1);
        Console.WriteLine("PASS: guest pointer speed bounds, permission revocation and readback");
    }
}
