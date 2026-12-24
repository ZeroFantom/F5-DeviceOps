using F5.Shared;
using System.Net;
using System.Net.Sockets;

namespace F5.AgentInternal;

internal static partial class OpenRgbSdk {
    // Motherboard, DRAM, GPU, cooler, internal LED strip, storage and case.
    // Never fan a PC colour out to a mouse, keyboard, monitor or virtual device.
    internal static bool PcTarget(Device d,string zone){
        if(!d.CanSelectDirect||d.Public.Vendor.Contains("Logitech",StringComparison.OrdinalIgnoreCase))return false;
        return zone switch{
            "dram"=>d.Public.Type==1,
            "both"=>d.Public.Type is 0 or 1,
            "board"=>d.Public.Type==0,
            "case"=>d.Public.Type is 0 or 2 or 3 or 4 or 14 or 15,
            "all"=>OpenRgbMachine.PcType(d.Public.Type),
            _=>false
        };
    }
    // Retain all members of explicit zones, including unsupported ones.
    // A partial write cannot count as success for the entire selection.
    static Device[] Group(Device[] devices,string zone)=>devices.Where(d=>zone switch{
        "board"=>d.Public.Type==0,
        "dram"=>d.Public.Type==1,
        "both"=>d.Public.Type is 0 or 1,
        _=>PcTarget(d,zone)
    }).ToArray();
    static bool Complete(Device[] targets,string zone)=>targets.Length>0&&targets.All(d=>PcTarget(d,zone))&&
        (zone!="both"||targets.Any(d=>d.Public.Type==0)&&targets.Any(d=>d.Public.Type==1));

    static async Task WriteGroup(string zone,Device[] chosen,uint rgb,Func<Device,Task<Device>> direct,
        Func<Task<Device[]>> enumerate,Func<Device,Action,Task> write,Func<bool> allowed,CancellationToken ct){
        void Check(){
            ct.ThrowIfCancellationRequested();
            if(!allowed())throw new InvalidOperationException("OpenRGB · разрешение на управление отозвано.");
        }
        void Validate(Device[] group,bool requireDirect,bool checkColor){
            if(!Complete(group,zone)||group.DistinctBy(d=>d.Identity).Count()!=group.Length||
               !group.Select(d=>d.Identity).SequenceEqual(chosen.Select(d=>d.Identity))||
               requireDirect&&group.Any(d=>!d.Public.Direct||d.Public.Leds<=0||d.Colors.Length!=d.Public.Leds))
                throw new InvalidOperationException("OpenRGB · изменился состав устройств или режим Direct.");
            if(checkColor&&group.Any(d=>d.Colors.Any(v=>(v&0xffffff)!=rgb)))
                throw new IOException("OpenRGB · итоговая проверка цвета не пройдена.");
        }
        Validate(chosen,false,false);
        Check();
        Validate(Group(await enumerate(),zone),false,false);
        foreach(var device in chosen){
            Check();
            var active=await direct(device);
            if(active.Identity!=device.Identity||!active.Public.Direct)
                throw new IOException("OpenRGB · не удалось включить Direct. Цвет не отправлен.");
        }
        // No colour packet until the whole selection is simultaneously in Direct.
        var ready=Group(await enumerate(),zone);
        Validate(ready,true,false);
        int confirmed=0;
        bool started=false;
        try{
            foreach(var device in ready){
                Check();
                await write(device,()=>started=true);
                confirmed++;
            }
            Validate(Group(await enumerate(),zone),true,true);
            Check();
        }catch(Exception e) when(started&&e is not OutOfMemoryException){
            var detail=confirmed==ready.Length?"Итоговая проверка всех устройств не завершена.":
                $"Подтверждено {confirmed} из {ready.Length} устройств.";
            var reason=e is OperationCanceledException?"Выполнение остановлено.":e.Message;
            throw new InvalidOperationException($"OpenRGB · возможна частичная запись цвета. {detail} {reason}",e);
        }
    }
    static async Task<Device> SelectDirect(Stream s,Device chosen,Func<bool> allowed,CancellationToken ct){
        var found=(await Enumerate(s,ct)).Single(d=>d.Identity==chosen.Identity);
        if(!found.CanSelectDirect||!allowed())throw new InvalidOperationException("OpenRGB · изменился список устройств.");
        if(found.Public.Direct)return found;
        await Send(s,(uint)found.Index,1100,[],ct);
        for(int i=0;i<10;i++){
            await Task.Delay(150,ct);
            var active=Parse(found.Index,await Query(s,(uint)found.Index,1,Word(Protocol),ct));
            if(!allowed()||active.Identity!=found.Identity)throw new IOException("OpenRGB · изменилось устройство.");
            if(active.Public.Direct)return active;
        }
        throw new IOException("OpenRGB · режим Direct не подтвердился для "+found.Public.Name+".");
    }
    internal static async Task<string> ApplyPc(string zone,string color,Func<bool> allowed,CancellationToken cancellation){
        if(!OpenRgbCommand.ValidColor(color))throw new InvalidDataException("Проверьте цвет.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(65));var ct=limit.Token;
        bool Ready()=>allowed()&&OpenRgbProfile.Owned()&&PcLighting.Exclusive();
        // OpenRGB's listener can accept connections before the SMBus scan completes.
        Device[] selected=[];
        bool strict=zone is "board" or "dram" or "both",stableGroup=false;
        for(int i=0,stable=0;i<24;i++){
            if(!Ready())throw new InvalidOperationException("OpenRGB · проверьте сервер и другие контроллеры.");
            Device[] current;
            try{current=Group(await List(ct),zone);}
            catch(Exception e) when((e is IOException or SocketException or OperationCanceledException)&&!ct.IsCancellationRequested){
                current=[];
            }
            stable=Complete(current,zone)&&current.Select(d=>d.Identity).SequenceEqual(selected.Select(d=>d.Identity))?stable+1:0;
            selected=current;
            if(stable>=2&&(zone!="all"||i>=5||current.Any(d=>d.Public.Type==1))){stableGroup=true;break;}
            await Task.Delay(500,ct);
        }
        if(strict&&!stableGroup)throw new InvalidOperationException(zone=="board"?
            "OpenRGB · не найдена плата с поддержкой Direct. Цвет не отправлен.":zone=="both"?
            "OpenRGB · нужны плата и все модули DRAM с поддержкой Direct. Цвет не отправлен. Проверьте доступ к SMBus.":
            "OpenRGB · не подтверждены модули DRAM с поддержкой Direct. Цвет не отправлен. Проверьте PawnIO и доступ к SMBus.");
        if(selected.Length==0)throw new InvalidOperationException(zone=="dram"?
            "OpenRGB · память не найдена в Direct. Проверьте драйвер PawnIO и доступ к SMBus.":
            "OpenRGB · нет подходящих устройств Direct. Проверьте PawnIO и число светодиодов в зонах.");
        if(selected.DistinctBy(d=>d.Identity).Count()!=selected.Length)
            throw new InvalidOperationException("OpenRGB · получены одинаковые идентификаторы устройств. Запись отменена.");
        uint x=Convert.ToUInt32(color[1..],16);var rgb=((x>>16)&255)|(x&0xff00)|((x&255)<<16);
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback,6742,ct);
        using var s=tcp.GetStream();await Init(s,ct);
        bool WriteAllowed()=>Ready()&&tcp.Available==0;
        Task Write(Device active,Action? writing=null)=>WriteAndVerify(s,active,rgb,color,WriteAllowed,ct,()=>{
            PcLighting.RequireMsiStopped();
            ct.ThrowIfCancellationRequested();
            if(!WriteAllowed())throw new InvalidOperationException("OpenRGB · изменились разрешения или контроллеры.");
            writing?.Invoke();
        });
        PcLighting.RequireMsiStopped();
        if(strict){
            await WriteGroup(zone,selected,rgb,device=>SelectDirect(s,device,WriteAllowed,ct),
                ()=>Enumerate(s,ct),Write,WriteAllowed,ct);
        }else foreach(var device in selected){
            var active=await SelectDirect(s,device,WriteAllowed,ct);
            await Write(active);
        }
        var area=zone=="both"?"MB и DRAM":selected.All(d=>d.Public.Type==1)?"DRAM":selected.Any(d=>d.Public.Type==1)?"ПК и DRAM":"ПК";
        return $"OpenRGB · {area} · {color}. SDK подтвердил цвет. Устройств — {selected.Length}, из них память — {selected.Count(d=>d.Public.Type==1)}.";
    }
}
