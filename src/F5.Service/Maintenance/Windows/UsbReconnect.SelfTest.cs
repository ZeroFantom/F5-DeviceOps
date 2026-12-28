internal static partial class UsbReconnect {
    /// <summary>Только искусственные деревья PnP и ответы PnPUtil. Никаких обращений к устройствам.</summary>
    static void ReturnSelfTest(Target t,Node usb,Node parent,Node mouse,Target headset,Node audio,Node endpoint){
        var input=new Snapshot([t],new(){[parent.Id]=parent,[usb.Id]=usb,[mouse.Id]=mouse},
            new(){[usb.Id]=parent.Id,[mouse.Id]=usb.Id});
        var ready=CheckReturn(t,input,input);
        var calls=new List<string>();
        Task<int> Invoke(string[] argv){calls.Add(string.Join(" ",argv));return Task.FromResult(0);}
        Task<ReturnState?> Confirm()=>Task.FromResult<ReturnState?>(ready);
        if(!Cycle(t,Invoke,Confirm).GetAwaiter().GetResult().Complete||
           !calls.SequenceEqual(["/remove-device "+usb.Id,"/scan-devices /instanceid "+parent.Id])||
           Cycle(t,Invoke,()=>Task.FromResult<ReturnState?>(null)).GetAwaiter().GetResult().Complete||
           Same(t,t with{Parent="changed"}))
            throw new Exception("USB return identity");
        calls.Clear();
        var failed=Cycle(t,args=>args[0]=="/remove-device"?throw new IOException():Invoke(args),Confirm).GetAwaiter().GetResult();
        if(failed.Complete||failed.Remove!=null||failed.State?.Ready!=true||
           calls.Count!=1||!calls[0].StartsWith("/scan-devices ",StringComparison.Ordinal))
            throw new Exception("Removal error lost or mandatory rescan omitted");

        var peer=usb with{Id=usb.Id.Replace("MI_00","MI_03")};
        var output=headset.Children[0];
        var mic=headset.Children[1];
        var tree=new Snapshot([headset],
            new(){[parent.Id]=parent,[audio.Id]=audio,[peer.Id]=peer,[output]=endpoint with{Id=output},[mic]=endpoint with{Id=mic}},
            new(){[audio.Id]=parent.Id,[peer.Id]=parent.Id,[output]=audio.Id,[mic]=audio.Id},
            new(){[output]=audio.Id,[mic]=audio.Id});
        if(!CheckReturn(headset,tree,tree).Ready)throw new Exception("Healthy USB audio interfaces");
        var wrongMic=tree with{Adapters=new(){[output]=audio.Id,[mic]="another USB function"}};
        if(CheckReturn(headset,tree,wrongMic) is not {Ready:false,Text:var detail}||!detail.Contains("Вход · 0 из 1"))
            throw new Exception("Unrelated microphone accepted");
        var noMedia=tree with{Targets=[],Rows=new(tree.Rows),Parents=new(tree.Parents)};
        noMedia.Rows.Remove(audio.Id);
        noMedia.Parents.Remove(audio.Id);
        noMedia.Parents.Remove(output);
        noMedia.Parents.Remove(mic);
        var missing=CheckReturn(headset,tree,noMedia);
        var result=new CycleResult(3010,0,missing);
        var report=result.Describe();
        if(missing.Ready||result.Complete||!report.Contains("HID · 1 из 1")||!report.Contains("Выход · 0 из 1")||
           !report.Contains("Вход · 0 из 1")||!report.Contains("запросила перезагрузку")||
           report.Contains("VID_")||report.Contains("MMDEVAPI")||report.Contains(parent.Id)||
           new CycleResult(0,3010,ready).Complete||new CycleResult(0,1,ready).Complete)
            throw new Exception("Stale audio endpoints, restart or PnP failure misreported");
        var lostHid=tree with{Rows=new(tree.Rows){[peer.Id]=peer with{Ok=false,Restart=true}}};
        if(CheckReturn(headset,tree,lostHid) is not {Ready:false,Restart:true})
            throw new Exception("Composite HID restart lost");
    }
}
