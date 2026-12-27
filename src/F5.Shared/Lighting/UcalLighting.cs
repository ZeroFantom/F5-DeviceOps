using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

/// <summary>Управляет подсветкой клавиатуры только в текущем сеансе через отдельно проверенный USB-интерфейс RGB.</summary>
public static class UcalLighting {
    static volatile string? lastError;
    /// <summary>Последняя ошибка передачи цвета клавиатуре в текущем сеансе.</summary>
    public static string? LastError=>lastError;
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_SetFeature(SafeFileHandle handle,byte[] data,uint length);

    // Sinowealth 010C direct mode. 16 x 6 slots are addressable by the UCAL.
    // No save/apply report. Stopping the stream releases control to the firmware.
    internal static byte[] Frame(string color){
        if(color is not {Length:7}||color[0]!='#'||!color.Skip(1).All(Uri.IsHexDigit))
            throw new InvalidOperationException("Выберите цвет в формате #RRGGBB.");
        var rgb=Convert.FromHexString(color.AsSpan(1));
        var data=new byte[520];
        new byte[]{6,8,0,0,1,0,0x7a,1}.CopyTo(data,0);
        for(int i=0;i<96;i++)rgb.CopyTo(data,8+3*i);
        return data;
    }
    static bool Matches(string actual,string? expected)=>actual is
        ("Redragon Ucal Pro · K673RGB-PRO" or "Redragon Ucal Pro · K673RGB-PRO-MAX")&&
        (expected==null||actual==expected);
    static void SendFrames(Func<bool> write,Action started,Func<int,bool> pause,CancellationToken token){
        int sent=0;
        while(!token.IsCancellationRequested){
            // A rejected frame ends this stream. Never retry writes in a loop.
            if(!write())throw new InvalidOperationException("Клавиатура перестала принимать цвет. Проверьте USB и другие контроллеры подсветки.");
            if(sent<3&&++sent==3)started();
            if(pause(sent<3?100:250))break;
        }
    }
    // A guest may replace frames temporarily, never the administrator's stream,
    // station rule or model binding. A later administrator command replaces this
    // session entirely, so a stale guest logout cannot undo it.
    sealed class GuestFrame(object owner,byte[] frame){
        internal readonly object Owner=owner;
        internal readonly byte[] Data=frame;
        internal readonly TaskCompletionSource Accepted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes;
        internal void Sent(){if(writes<3&&++writes==3)Accepted.TrySetResult();}
    }
    sealed class Session {
        internal volatile GuestFrame? Guest;
        internal bool GuestOnly;
        byte[]? lastFrame;
        int consecutive;
        long lastSent;
        volatile string? active;

        // Only the USB writer publishes a colour, including temporary guest frames.
        internal string? Current(long now) => !Stop.IsCancellationRequested &&
            now - Volatile.Read(ref lastSent) is >= 0 and <= 2000 ? active : null;

        internal bool Write(byte[] data,Func<byte[],bool> send){
            var guest=Guest;
            var frame=guest?.Data??data;
            if(!ReferenceEquals(lastFrame,frame)){
                lastFrame=frame;
                consecutive=0;
                active=null;
            }
            if(!send(frame)){active=null;return false;}
            Volatile.Write(ref lastSent,Environment.TickCount64);
            if(consecutive<3&&++consecutive==3)active="#"+Convert.ToHexString(frame.AsSpan(8,3));
            guest?.Sent();return true;
        }
        internal bool OwnedBy(object owner)=>ReferenceEquals(Guest?.Owner,owner);
        internal readonly CancellationTokenSource Stop=new();
        internal readonly TaskCompletionSource<string> Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Pump=Task.CompletedTask;
        internal void Run(string? expected,Func<bool> permitted,byte[] data){
            try{
                var token=Stop.Token;
                token.ThrowIfCancellationRequested();
                var name=PeripheralNames.WithVerifiedUcal((handle,model)=>{
                    // Bind the decision and the first frame to exactly the handle
                    // that supplied the model, not a cached inventory observation.
                    if(!Matches(model,expected))throw new InvalidOperationException("Подключена другая модель клавиатуры. Сохранённый цвет не применён.");
                    if(!permitted())throw new InvalidOperationException("Нет разрешения на изменение подсветки клавиатуры.");
                    bool Send(byte[] frame)=>HidD_SetFeature(handle,frame,(uint)frame.Length);
                    SendFrames(()=>Write(data,Send),
                        ()=>Started.TrySetResult(model),token.WaitHandle.WaitOne,token);
                },token);
                if(name==null)throw new InvalidOperationException("Подключите одну Redragon Ucal Pro или Pro Max по USB. Код модели не подтверждён.");
            }catch(Exception error){
                var failure=error is InvalidOperationException?error:new InvalidOperationException("Не удалось включить подсветку Redragon. Проверьте подключение по USB.");
                if(!Started.TrySetException(failure)&&!Stop.IsCancellationRequested)lastError=failure.Message;
            }finally{active=null;}
        }
    }
    static readonly SemaphoreSlim Gate=new(1,1);
    static volatile Session? current;
    /// <summary>Цвет устойчивой активной передачи по USB. Чтение не обращается к устройству.</summary>
    public static string? ActiveColor => current?.Current(Environment.TickCount64);
    static async Task StopCurrent(){
        if(current==null)return;
        current.Stop.Cancel();
        try{await current.Pump.WaitAsync(TimeSpan.FromSeconds(2));}
        catch(TimeoutException){throw new InvalidOperationException("Клавиатура не отвечает. Вторая передача цвета не запущена.");}
        current.Stop.Dispose();
        current=null;
        lastError=null;
    }
    /// <summary>Запускает передачу цвета на совместимую клавиатуру и формирует сообщение с названием модели.</summary>
    public static async Task<string> Apply(string color,CancellationToken ct){
        var model=await ApplyVerified(color,null,()=>true,ct);
        return $"{model} · передаём {color} до возврата эффекта или выхода из агента.";
    }
    /// <summary>Проверяет право управления и ожидаемую модель перед запуском нового потока цвета.</summary>
    public static async Task<string> ApplyVerified(string color,string? expected,Func<bool> permitted,CancellationToken ct){
        var frame=Frame(color);
        await Gate.WaitAsync(ct);
        try{
            if(!permitted())throw new InvalidOperationException("Нет разрешения на изменение подсветки клавиатуры.");
            await StopCurrent();
            ct.ThrowIfCancellationRequested();
            return await Start(new Session(),expected,permitted,frame,ct);
        }finally{Gate.Release();}
    }
    static async Task<string> Start(Session next,string? expected,Func<bool> permitted,byte[] frame,CancellationToken ct){
        current=next;
        next.Pump=Task.Run(()=>next.Run(expected,permitted,frame));
        try{return await next.Started.Task.WaitAsync(TimeSpan.FromSeconds(4),ct);}
        catch(TimeoutException){next.Stop.Cancel();throw new InvalidOperationException("Нет ответа от контроллера Redragon по USB.");}
        catch{next.Stop.Cancel();throw;}
    }
    /// <summary>Временно применяет цвет гостя, сохраняя возможность вернуться к текущей клубной подсветке.</summary>
    public static async Task ApplyGuest(object owner,string color,Func<bool> permitted,CancellationToken ct){
        ArgumentNullException.ThrowIfNull(owner);
        var guest=new GuestFrame(owner,Frame(color));
        await Gate.WaitAsync(ct);
        try{
            if(!permitted())throw new InvalidOperationException("Нет разрешения на изменение подсветки клавиатуры.");
            if(current==null||current.Pump.IsCompleted){
                await StopCurrent();
                ct.ThrowIfCancellationRequested();
                await Start(new Session{Guest=guest,GuestOnly=true},null,permitted,guest.Data,ct);
                return;
            }
            var stream=current;
            stream.Guest=guest;
            try{
                var done=await Task.WhenAny(guest.Accepted.Task,stream.Pump).WaitAsync(TimeSpan.FromSeconds(4),ct);
                if(done!=guest.Accepted.Task)throw new InvalidOperationException("Передача цвета Redragon прервана.");
            }catch{
                if(stream.GuestOnly)await StopCurrent();
                else stream.Guest=null;
                throw;
            }
        }finally{Gate.Release();}
    }
    /// <summary>Снимает гостевой цвет только для указанного владельца и при необходимости останавливает передачу.</summary>
    public static async Task ReleaseGuest(object owner){
        await Gate.WaitAsync();
        try{
            if(current==null||!current.OwnedBy(owner))return;
            if(current.GuestOnly)await StopCurrent();
            else current.Guest=null;
        }finally{Gate.Release();}
    }
    /// <summary>Останавливает передачу RGB и возвращает управление встроенным эффектам клавиатуры.</summary>
    public static async Task<string> Restore(CancellationToken ct){
        await Gate.WaitAsync(ct);
        try{
            if(current==null)return "F5 не управляет подсветкой этой клавиатуры.";
            await StopCurrent();
            return "Передача цвета остановлена. Подсветкой снова управляет клавиатура.";
        }finally{Gate.Release();}
    }
    internal static void SelfTest(){
        const string pro="Redragon Ucal Pro · K673RGB-PRO",max=pro+"-MAX";
        if(!Matches(pro,null)||!Matches(max,max)||Matches(max,pro)||Matches(pro,max)||Matches("Gaming Keyboard",null))
            throw new InvalidOperationException("UCAL restore requires the exact model");
        var f=Frame("#13e0A6");
        if(f.Length!=520||!f.AsSpan(0,8).SequenceEqual(new byte[]{6,8,0,0,1,0,122,1})||
            Enumerable.Range(0,96).Any(i=>!f.AsSpan(8+3*i,3).SequenceEqual(new byte[]{19,224,166}))||
            f.Skip(296).Any(n=>n!=0))throw new InvalidOperationException("UCAL direct lighting frame");
        if(!Frame("#AC38FF").AsSpan(8+35*3,3).SequenceEqual(new byte[]{0xac,0x38,0xff}))
            throw new InvalidOperationException("UCAL slot 35 must receive the selected RGB");
        var owner=new object();
        var layer=new GuestFrame(owner,Frame("#AA33FF"));
        var stream=new Session{Guest=layer};
        using(stream.Stop){
            if(stream.OwnedBy(new object())||!stream.OwnedBy(owner)||stream.GuestOnly||
                !stream.Write(f,b=>b==layer.Data)||!stream.Write(f,b=>b==layer.Data)||layer.Accepted.Task.IsCompleted||
                !stream.Write(f,b=>b==layer.Data)||!layer.Accepted.Task.IsCompletedSuccessfully)
                throw new Exception("UCAL guest frame isolation");
            if(stream.Current(Environment.TickCount64)!="#AA33FF")throw new Exception("Missing UCAL guest colour");
            stream.Guest=null;
            if(!stream.Write(f,b=>b==f)||stream.OwnedBy(owner)||stream.Current(Environment.TickCount64)!=null)
                throw new Exception("UCAL guest fallback");
            if(!stream.Write(f,_=>true)||!stream.Write(f,_=>true)||stream.Current(Environment.TickCount64)!="#13E0A6"||
                stream.Current(Environment.TickCount64+2500)!=null||stream.Write(f,_=>false)||stream.Current(Environment.TickCount64)!=null)
                throw new Exception("Stale or rejected UCAL colour");
        }
        int writes=0,starts=0;
        List<int> pauses=[];
        SendFrames(()=>++writes>0,()=>{if(writes!=3)throw new Exception("UCAL startup timing");starts++;},
            ms=>{pauses.Add(ms);return writes==6;},default);
        if(starts!=1||!pauses.SequenceEqual([100,100,250,250,250,250]))
            throw new InvalidOperationException("UCAL direct mode frequency");
        writes=0;
        try{
            SendFrames(()=>++writes<2,()=>throw new Exception("UCAL failed startup"),_=>false,default);
            throw new Exception("UCAL write failure ignored");
        }catch(InvalidOperationException){}
        SendFrames(()=>++writes>0,()=>{},_=>true,new CancellationToken(true));
        if(writes!=2)throw new Exception("UCAL write after failure or cancellation");
        foreach(string bad in new[]{"","ffffff","#AB00QQ","#1234567"}){
            try{Frame(bad);}catch(InvalidOperationException){continue;}
            throw new InvalidOperationException("UCAL accepted invalid color");
        }
    }
}
