using System.Globalization;
using System.Runtime.InteropServices;
using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Временная настройка системного указателя и ускорения; возврат только собственных подтверждённых изменений.</summary>
internal sealed class GuestMouseTuning {
    internal const string Check="hub_mouse_check",Speed="hub_mouse_speed",AccelerationOff="hub_mouse_acceleration_off",Restore="hub_mouse_restore";
    internal record State(int Speed,int Threshold1,int Threshold2,int Acceleration);
    State? original,last;
    readonly object gate=new();
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool GetSpeed(uint action,uint param,out int value,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool SetSpeed(uint action,uint param,IntPtr value,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool GetMouse(uint action,uint param,[Out] int[] values,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool SetMouse(uint action,uint param,[In] int[] values,uint flags);
    static bool Valid(State s)=>s.Speed is >=1 and <=20&&s.Threshold1 is >=0 and <=32767&&s.Threshold2 is >=0 and <=32767&&s.Acceleration is >=0 and <=2;
    internal static State? Read(){
        var v=new int[3];
        if(!OperatingSystem.IsWindows()||!GetSpeed(0x70,0,out int speed,0)||!GetMouse(0x0003,0,v,0))return null;
        var state=new State(speed,v[0],v[1],v[2]);return Valid(state)?state:null;
    }
    static bool WriteSpeed(int value)=>SetSpeed(0x71,0,new IntPtr(value),0);
    static bool WriteAcceleration(State value)=>SetMouse(0x0004,0,[value.Threshold1,value.Threshold2,value.Acceleration],0);
    static bool SameAcceleration(State a,State b)=>a.Threshold1==b.Threshold1&&a.Threshold2==b.Threshold2&&a.Acceleration==b.Acceleration;
    internal static string Describe(State s)=>"Скорость Windows: "+s.Speed+"/20 · ускорение: "+(s.Acceleration==0?"выключено":"включено (режим "+s.Acceleration+")")+". Это не аппаратный DPI.";
    internal static bool Supports(string action)=>action is Check or Speed or AccelerationOff or Restore;
    internal GuestActionResult Run(GuestAction action,Func<bool> allowed)=>Execute(action,allowed,Read,WriteSpeed,WriteAcceleration);
    internal GuestActionResult Execute(GuestAction action,Func<bool> allowed,Func<State?> read,Func<int,bool> speed,Func<State,bool> acceleration){
        lock(gate){
            if(!Supports(action.Name)||!allowed()||read() is not {} before||!Valid(before))return new(false,"Текущие параметры указателя не подтверждены или нет разрешения.");
            if(action.Name==Check&&action.Value==null)return new(true,Describe(before)+(original!=null&&last==before?" · доступен возврат исходных настроек F5.":""));
            if(action.Name!=Speed&&action.Value!=null)return new(false,GuestMcp.Denied);
            if(last!=null&&before!=last){
                original=null;last=null;
                if(action.Name==Restore)return new(false,"Настройки уже изменились вне Game Hub. F5 не будет перезаписывать их.");
            }
            if(action.Name==Restore&&original==null)return new(false,"Нет подтверждённых изменений Game Hub для возврата.");
            State target;
            if(action.Name==Speed){
                if(!int.TryParse(action.Value,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n is <1 or >20)return new(false,"Допустимая скорость: 1–20.");
                target=before with{Speed=n};
            }else if(action.Name==AccelerationOff)target=before with{Acceleration=0};
            else if(action.Name==Restore)target=original!;
            else return new(false,GuestMcp.Denied);
            if(target==before){if(action.Name==Restore){original=null;last=null;}return new(true,Describe(before)+" Изменений нет.");}
            if(!allowed()||read()!=before||!allowed())return new(false,"Состояние изменилось или разрешение отозвано.");
            var initial=original??before;
            var expected=before;
            // Each setting is written and verified separately. If a later write fails, keep track of the confirmed intermediate state.
            if(target.Speed!=before.Speed){
                var next=expected with{Speed=target.Speed};
                if(!speed(target.Speed)||read()!=next){original=null;last=null;return new(false,"Изменение скорости не подтверждено; проверьте параметры Windows.");}
                expected=next;original=initial;last=expected;
            }
            if(!SameAcceleration(expected,target)){
                if(!allowed()||read()!=expected||!allowed())return new(false,"Дальнейшее изменение отменено. Проверьте текущие настройки; подтверждённые изменения можно вернуть.");
                if(!acceleration(target)||read()!=target){if(read()!=expected){original=null;last=null;}return new(false,"Изменение ускорения не подтверждено. Проверьте параметры Windows.");}
                expected=target;original=initial;last=expected;
            }
            if(action.Name==Restore){original=null;last=null;}
            return new(true,Describe(expected)+(action.Name==Restore?" Исходные параметры Game Hub восстановлены.":" Изменено временно, без записи в реестр."));
        }
    }
    internal static (int Original,int Target)? ParseTrial(string value)
    {
        if(value.Length is <3 or >5||value.Split(',') is not [var before,var after])return null;
        if(!int.TryParse(before,NumberStyles.None,CultureInfo.InvariantCulture,out var a)||a is <1 or >20||
           !int.TryParse(after,NumberStyles.None,CultureInfo.InvariantCulture,out var b)||b is <1 or >20)return null;
        return (a,b);
    }

    /// <summary>Независимый процесс хранит значение до пробы. При отказе или потере родителя возвращает только своё изменение.</summary>
    internal static string Trial((int Original,int Target) requested,Func<bool> live,Func<bool> confirm,Action ready)=>
        TrialCore(requested,live,confirm,ready,Read,WriteSpeed);

    static string TrialCore((int Original,int Target) requested,Func<bool> live,Func<bool> confirm,Action ready,Func<State?> read,Func<int,bool> write)
    {
        if(!live()||requested.Target is <1 or >20||read() is not {} before||!Valid(before)||before.Speed!=requested.Original)return "cancelled";
        var target=before with{Speed=requested.Target};
        if(target==before)return "unchanged";
        if(!live()||read()!=before||!write(target.Speed))return "cancelled";
        bool kept=false;
        try
        {
            if(read()==target&&live())
            {
                ready();
                kept=confirm()&&live()&&read()==target;
            }
        }
        finally
        {
            // Do not undo a change another application made in the meantime.
            if(!kept&&read()==target)write(before.Speed);
        }
        return kept?"kept":read()==before?"restored":"unconfirmed";
    }

    internal async Task<GuestActionResult> PreviewSpeed(string? speed,Func<bool> allowed,Func<CancellationToken,Task<bool>> confirm,CancellationToken stop)
    {
        if(!allowed()||Read() is not {} before)return new(false,GuestMcp.Denied);
        var request=before.Speed.ToString(CultureInfo.InvariantCulture)+","+speed;
        var reply=await GuestDisplayPreview.Pointer(request,allowed,confirm,stop);
        if(!reply.Ok||!allowed()||ParseTrial(request) is not {} trial||Read() is not {} after||
            after!=(before with{Speed=trial.Target})||before==after)return reply;
        lock(gate)
        {
            if(last!=before)original=before;
            last=after;
        }
        return reply;
    }

    internal static void SelfTest(){
        var lease=new GuestMouseTuning();var initial=new State(10,6,10,1);var actual=initial;int writes=0;
        State? ReadFake()=>actual;bool SpeedFake(int n){actual=actual with{Speed=n};writes++;return true;}
        bool AccFake(State s){actual=s;writes++;return true;}
        GuestActionResult Run(string action,string? value=null,bool allowed=true)=>lease.Execute(new(action,value,""),()=>allowed,ReadFake,SpeedFake,AccFake);
        if(!Run(Check).Ok||writes!=0||!Run(Speed,"12").Ok||!Run(AccelerationOff).Ok||actual.Acceleration!=0||actual.Speed!=12||
            !Run(Restore).Ok||actual!=initial||writes!=4||Run(Restore).Ok||Run(Speed,"21").Ok||Run(Speed,"8",false).Ok)throw new Exception("Mouse tuning restore");
        if(!Run(Speed,"8").Ok)throw new Exception("Mouse tuning set");actual=actual with{Speed=9};
        if(Run(Restore).Ok||actual.Speed!=9)throw new Exception("Mouse tuning overwrote external change");
        actual=initial;
        string TrialTest(Func<bool> keep)=>TrialCore((10,12),()=>true,keep,()=>{},ReadFake,SpeedFake);
        if(ParseTrial("10,21")!=null||ParseTrial("10,12,9")!=null||
            TrialTest(()=>false)!="restored"||actual!=initial||
            TrialTest(()=>{actual=actual with{Speed=9};return false;})!="unconfirmed"||actual.Speed!=9)
            throw new Exception("Mouse trial cancellation or external change");
        actual=initial;
        try{TrialTest(()=>throw new IOException());}catch(IOException){}
        if(actual!=initial||TrialTest(()=>true)!="kept"||actual.Speed!=12)throw new Exception("Mouse trial parent closure or confirmation");
        Console.WriteLine("PASS: temporary pointer acceleration, speed and compare-before-restore");
    }
}
