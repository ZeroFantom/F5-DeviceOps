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
            "board"=>d.Public.Type==0,
            "case"=>d.Public.Type is 0 or 2 or 3 or 4 or 14 or 15,
            "all"=>OpenRgbMachine.PcType(d.Public.Type),
            _=>false
        };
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
        for(int i=0,stable=0;i<24;i++){
            if(!Ready())throw new InvalidOperationException("OpenRGB · проверьте сервер и другие контроллеры.");
            Device[] current;
            try{current=(await List(ct)).Where(d=>PcTarget(d,zone)).ToArray();}
            catch(Exception e) when((e is IOException or SocketException or OperationCanceledException)&&!ct.IsCancellationRequested){
                current=[];
            }
            stable=current.Length>0&&current.Select(d=>d.Identity).SequenceEqual(selected.Select(d=>d.Identity))?stable+1:0;
            selected=current;
            if(stable>=2&&(zone!="all"||i>=5||current.Any(d=>d.Public.Type==1)))break;
            await Task.Delay(500,ct);
        }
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
        foreach(var device in selected){
            var active=await SelectDirect(s,device,WriteAllowed,ct);
            await WriteAndVerify(s,active,rgb,color,WriteAllowed,ct);
        }
        var area=selected.All(d=>d.Public.Type==1)?"DRAM":selected.Any(d=>d.Public.Type==1)?"ПК и DRAM":"ПК";
        return $"OpenRGB · {area} · {color}. SDK подтвердил цвет. Устройств — {selected.Length}, из них память — {selected.Count(d=>d.Public.Type==1)}.";
    }
}
