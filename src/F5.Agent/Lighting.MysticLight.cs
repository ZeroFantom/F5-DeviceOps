using System.Globalization;
using System.Runtime.InteropServices;

// MSI Mystic Light SDK 1.0.0.08. Both device types and counts are SAFEARRAY(BSTR).
static partial class Lighting {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiDevices(
        [MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] types,
        [MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] counts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiNames([MarshalAs(UnmanagedType.BStr)]string type,
        [MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] names);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiInfo([MarshalAs(UnmanagedType.BStr)]string type,uint index,
        [MarshalAs(UnmanagedType.BStr)]out string name,[MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]out string[] styles);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiStyle([MarshalAs(UnmanagedType.BStr)]string type,uint index,[MarshalAs(UnmanagedType.BStr)]string style);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiSet([MarshalAs(UnmanagedType.BStr)]string type,uint index,uint r,uint g,uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiGet([MarshalAs(UnmanagedType.BStr)]string type,uint index,out uint r,out uint g,out uint b);
    // The 1.0.0.08 C# sample passes the original SAFEARRAY by reference, plus
    // one DWORD per LED in each channel. Area IDs are not array offsets.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MsiSync([MarshalAs(UnmanagedType.BStr)]string type,
        [MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_BSTR)]ref string[] names,[In]int[] r,[In]int[] g,[In]int[] b);
    sealed record MsiApi(MsiSet Set,MsiGet Get,MsiNames? Names=null,MsiInfo? Info=null,MsiStyle? Style=null,MsiSync? Sync=null);
    sealed class MsiTimeout(string message):TimeoutException(message);
    static void CheckMsiTimeout(int code,string stage){
        if(code==-2)throw new MsiTimeout(stage+" · "+MsiError(code));
    }
    static T? OptionalMsi<T>(IntPtr h,string name) where T:Delegate=>NativeLibrary.TryGetExport(h,name,out var p)
        ?Marshal.GetDelegateForFunctionPointer<T>(p):null;

    static string MsiError(int code)=>code+" ("+(code switch{
        -1=>"сбой SDK",-2=>"истекло время ожидания",-3=>"проверьте MSI Center и модуль Mystic Light",
        -4=>"SDK не инициализирован",-101=>"недопустимый параметр",-102=>"устройство или зона не найдены",
        -103=>"функция не поддерживается этой зоной",_=>"неизвестный ответ SDK"
    })+")";

    // Normalize only for filtering. Every native call requires the original device ID.
    static string MsiCategory(string type)=>type.Trim().ToUpperInvariant() switch{
        "MSI_MB" or "MOTHERBOARD"=>"MB","MSI_VGA"=>"VGA","MSI_GPU"=>"GPU",
        "MSI_FAN"=>"FAN","MSI_LEDSTRIP"=>"LEDSTRIP","MSI_DRAM"=>"DRAM",var other=>other
    };
    static readonly HashSet<string> BoardOnly=["MB","VGA","GPU","FAN","LEDSTRIP"];
    static bool TargetAllowed(string type,bool reserveMemory,HashSet<string> allow){
        var category=MsiCategory(type);
        return allow.Contains(category)&&(!reserveMemory||BoardOnly.Contains(category));
    }
    static HashSet<string> MsiTargets(){
        var config=Path.Combine(Sdk,"msi-targets.txt");
        return File.Exists(config)
            ?File.ReadAllLines(config).Select(MsiCategory).Where(x=>x.Length>0&&!x.StartsWith('#')).ToHashSet()
            :new HashSet<string>(BoardOnly){"DRAM"};
    }
    internal static bool MsiBoardAllowed()=>MsiTargets().Contains("MB");
    internal static bool MsiMemoryAllowed()=>MsiTargets().Contains("DRAM")&&
        !F5.AgentInternal.RgbLocal.ReserveMemory(F5.AgentInternal.RgbLocal.Observe());
    static int ZoneCount(string text,bool hasAreaMap=false){
        if(!int.TryParse(text?.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n<0||n>128&&!hasAreaMap)
            throw new InvalidDataException("Mystic Light не вернул корректное число зон.");
        // For long addressable strips, use explicit area IDs only. Never
        // generate one SDK operation for every pixel of the strip.
        return n<=128?n:0;
    }

    // The vendor sample returns "area index:LED name". Several individual LEDs
    // on one ARGB header can have the same index. SetLedColor operates on areas.
    static uint? NamedArea(string? name){
        if(name==null)return null;
        var colon=name.IndexOf(':');
        return colon>0&&colon<name.Length-1&&uint.TryParse(name.AsSpan(0,colon).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)&&index<128
            ?index:null;
    }
    static string? SolidStyle(string[]? styles){
        foreach(var name in new[]{"NoAnimation","No animation","Steady","Static","Static Color","Always On","Steady On","Постоянное свечение"})
            if(styles?.FirstOrDefault(style=>name.Equals(style?.Trim(),StringComparison.OrdinalIgnoreCase)) is {} supported)return supported;
        return null;
    }
    sealed record MsiBatch(string Style,string[] Names);
    sealed record MsiZone(string Type,uint Index,string Name,string? Solid,MsiBatch? Batch=null);
    static IEnumerable<MsiZone> MsiZones(MsiApi api,string type,string count,Func<bool>? permitted){
        RequirePermission(permitted);
        var raw=api.Names!=null&&api.Names(type,out var list)==0&&list!=null?list:[];
        var names=new SortedSet<uint>(raw.Select(NamedArea).OfType<uint>());
        var size=ZoneCount(count,names.Count>0);
        // Fallback for older modules without names. Probe any gaps only via
        // read-only GetLedInfo so a sparse map never triggers a speculative write.
        var indices=new SortedSet<uint>(names);
        if(names.Count==0||(names.Count<size&&api.Info!=null))
            for(uint i=0;i<size;i++)indices.Add(i);
        foreach(var index in indices){
            RequirePermission(permitted);
            var label=type+"["+index+"]";
            string? solid=null;
            MsiBatch? batch=null;
            if(api.Info!=null){
                int rc=api.Info(type,index,out var name,out var styles);
                if(rc==0){
                    if(!string.IsNullOrWhiteSpace(name))label+=" "+name.Trim();
                    solid=SolidStyle(styles);
                    if(index==0&&MsiCategory(type)=="MB"&&styles?.FirstOrDefault(s=>
                        "Direct All Sync".Equals(s,StringComparison.OrdinalIgnoreCase)) is {} direct)
                        batch=new(direct,raw);
                }else if(names.Count>0&&!names.Contains(index)){
                    if(rc is -101 or -102 or -103)continue;
                    throw new InvalidOperationException($"Mystic Light · {label} · опрос зоны · "+MsiError(rc));
                }
            }
            yield return new(type,index,label,solid,batch);
        }
    }

    static bool MsiMatches(MsiApi api,MsiZone zone,(byte R,byte G,byte B) c,Func<bool>? permitted,out int code){
        RequirePermission(permitted);
        code=api.Get(zone.Type,zone.Index,out var r,out var g,out var b);
        return code==0&&r==c.R&&g==c.G&&b==c.B;
    }
    static string? VerifyMsiZone(MsiApi api,MsiZone zone,(byte R,byte G,byte B) c,Func<bool>? permitted,int writeCode){
        int rc=0;
        for(int attempt=0;attempt<3;attempt++){
            if(attempt>0)Thread.Sleep(100);
            if(MsiMatches(api,zone,c,permitted,out rc))return null;
        }
        CheckMsiTimeout(writeCode,zone.Name+" · запись");
        CheckMsiTimeout(rc,zone.Name+" · чтение");
        return rc==0?"прочитан другой цвет":"чтение · "+MsiError(rc);
    }
    static string? ApplyMsiZone(MsiApi api,MsiZone zone,(byte R,byte G,byte B) c,bool repairOnly,Func<bool>? permitted){
        if(repairOnly&&MsiMatches(api,zone,c,permitted,out _))return null;
        if(api.Style!=null&&zone.Solid!=null){
            RequirePermission(permitted);
            var mode=api.Style(zone.Type,zone.Index,zone.Solid);
            CheckMsiTimeout(mode,zone.Name+" · режим "+zone.Solid);
            if(mode!=0)return "режим "+zone.Solid+" · "+MsiError(mode);
            if(zone.Solid.Equals("NoAnimation",StringComparison.OrdinalIgnoreCase))Thread.Sleep(300);
        }
        RequirePermission(permitted);
        int rc=api.Set(zone.Type,zone.Index,c.R,c.G,c.B);
        if(rc is not (0 or -2))return "запись · "+MsiError(rc);
        // A timed-out acknowledgement may still have changed the colour.
        return VerifyMsiZone(api,zone,c,permitted,rc);
    }

    static bool ApplyMsiBatch(MsiApi api,MsiZone[] board,(byte R,byte G,byte B) c,Func<bool>? permitted,List<string> errors){
        // A late reply or a different device may have caused the first timeout.
        // Do not change the board's effect when the colour is already confirmed.
        if(board.All(z=>MsiMatches(api,z,c,permitted,out _)))return false;
        var first=board.FirstOrDefault(z=>z.Index==0);
        if(first?.Batch is not {} batch||api.Style==null||api.Sync==null)
            throw new InvalidOperationException("Плата или SDK не сообщает о поддержке режима.");
        var names=batch.Names;
        if(names.Length==0)throw new MissingLedMap($"Имена LED отсутствуют. Разъёмов платы: {board.Length}.");
        if(names.Length>65536||names.Any(n=>NamedArea(n)==null)||
            !board.Select(z=>z.Index).ToHashSet().SetEquals(names.Select(n=>NamedArea(n)!.Value)))
            throw new InvalidOperationException($"SDK вернул неполную карту светодиодов. Зон: {board.Length}, имён: {names.Length}.");
        var r=Enumerable.Repeat((int)c.R,names.Length).ToArray();
        var g=Enumerable.Repeat((int)c.G,names.Length).ToArray();
        var b=Enumerable.Repeat((int)c.B,names.Length).ToArray();
        RequirePermission(permitted);
        int mode=api.Style(first.Type,0,batch.Style);
        if(mode!=0)throw new InvalidOperationException(first.Name+" · режим "+batch.Style+" · "+MsiError(mode));
        RequirePermission(permitted);
        int rc=api.Sync(first.Type,ref names,r,g,b);
        if(rc is not (0 or -2))throw new InvalidOperationException(first.Type+" · групповая запись · "+MsiError(rc));
        foreach(var zone in board)
            if(VerifyMsiZone(api,zone,c,permitted,rc) is {} error)errors.Add(zone.Name+" · "+error);
        return true;
    }

    static string MsiAttempt(string hex,Func<bool>? permitted,bool repairOnly,bool direct){
        RequirePermission(permitted);
        var c=ParseColor(hex);
        var h=Load("MysticLight_SDK_x64.dll");
        bool initialized=false;
        try{
            int rc=Export<MsiInit>(h,"MLAPI_Initialize")();
            CheckMsiTimeout(rc,"запуск");
            if(rc!=0)throw new InvalidOperationException("Mystic Light · запуск · "+MsiError(rc));
            initialized=true;
            rc=Export<MsiDevices>(h,"MLAPI_GetDeviceInfo")(out var types,out var counts);
            CheckMsiTimeout(rc,"список устройств");
            if(rc!=0)throw new InvalidOperationException("Mystic Light · список устройств · "+MsiError(rc));
            if(types==null||counts==null||types.Length!=counts.Length||types.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Mystic Light вернул некорректный список устройств.");
            if(types.Length==0)throw new InvalidOperationException("Mystic Light не обнаружил устройств. Проверьте модуль в MSI Center.");
            var config=Path.Combine(Sdk,"msi-targets.txt");
            var allow=MsiTargets();
            var reserveMemory=F5.AgentInternal.RgbLocal.ReserveMemory(F5.AgentInternal.RgbLocal.Observe());
            var selected=Enumerable.Range(0,types.Length).Where(i=>TargetAllowed(types[i],reserveMemory,allow)).ToArray();
            if(selected.Length==0){
                var reason=reserveMemory&&types.Any(t=>allow.Contains(MsiCategory(t)))?"Память зарезервирована для FURY CTRL.":
                    File.Exists(config)?"Проверьте список msi-targets.txt.":"Нет поддерживаемых зон ПК.";
                throw new InvalidOperationException($"Mystic Light обнаружил {string.Join(", ",types)}. "+reason);
            }
            var api=new MsiApi(Export<MsiSet>(h,"MLAPI_SetLedColor"),Export<MsiGet>(h,"MLAPI_GetLedColor"),
                OptionalMsi<MsiNames>(h,"MLAPI_GetLedName"),OptionalMsi<MsiInfo>(h,"MLAPI_GetLedInfo"),OptionalMsi<MsiStyle>(h,"MLAPI_SetLedStyle"),
                OptionalMsi<MsiSync>(h,"MLAPI_SetLedColorsSync"));
            var zones=selected.SelectMany(i=>MsiZones(api,types[i],counts[i],permitted)).DistinctBy(x=>(x.Type,x.Index)).ToArray();
            if(zones.Length==0)throw new InvalidOperationException($"Mystic Light не сообщил зон для {string.Join(", ",selected.Select(i=>types[i]))}. Проверьте подсветку платы в MSI Center.");
            var errors=new List<string>();
            bool batchWritten=false;
            if(direct){
                var boards=zones.Where(z=>MsiCategory(z.Type)=="MB").GroupBy(z=>z.Type).ToArray();
                if(boards.Length==0)throw new InvalidOperationException("Нет разрешённой платы для Direct All Sync.");
                foreach(var board in boards)batchWritten|=ApplyMsiBatch(api,board.ToArray(),c,permitted,errors);
            }
            // Direct All Sync is only for the motherboard. Other selected devices
            // may have completed before the timeout. Recheck before any repair.
            foreach(var zone in zones.Where(z=>!direct||MsiCategory(z.Type)!="MB")){
                try{
                    if(ApplyMsiZone(api,zone,c,repairOnly||direct,permitted) is {} error)errors.Add(zone.Name+" · "+error);
                }catch(MsiTimeout ex) when(MsiCategory(zone.Type)!="MB"){
                    errors.Add(ex.Message);
                }
            }
            if(errors.Count>0)throw new InvalidOperationException($"Mystic Light · подтверждено {zones.Length-errors.Count}/{zones.Length}. "+string.Join(". ",errors.Take(8)));
            var method=batchWritten?"Direct All Sync · ":direct?"Плата уже нужного цвета · ":"";
            return method+$"Mystic Light SDK подтвердил чтением цвет {hex} для {zones.Length} зон ПК. "+string.Join(", ",zones.Take(8).Select(x=>x.Name))+
                (reserveMemory?" Память оставлена FURY CTRL.":"")+" Проверьте подсветку визуально.";
        }finally{
            try{if(initialized)OptionalMsi<MsiInit>(h,"MLAPI_Release")?.Invoke();}
            finally{NativeLibrary.Free(h);}
        }
    }

    static void MsiContractSelfTest(){
        if(SolidStyle(["Волна","Радуга","Постоянное свечение"])!="Постоянное свечение"||
           SolidStyle(["Радуга","Выключено","Волна"])!=null)
            throw new InvalidOperationException("Mystic Light static style selection");
        var allow=new HashSet<string>{"MB","VGA","DRAM","CUSTOM-ZONE"};
        if(!TargetAllowed("MSI_MB",true,allow)||!TargetAllowed("Motherboard",true,allow)||!TargetAllowed("VGA",true,allow)||
            TargetAllowed("MSI_DRAM",true,allow)||TargetAllowed("custom-zone",true,allow)||!TargetAllowed("DRAM",false,allow)||
            TargetAllowed("MSI_KEYBOARD",false,allow)||TargetAllowed("MSI_MB",false,["VGA"]))
            throw new InvalidOperationException("Mystic Light controller isolation");
        var countParameter=typeof(MsiDevices).GetMethod("Invoke")!.GetParameters()[1];
        if(countParameter.ParameterType!=typeof(string[]).MakeByRefType()||ZoneCount("12")!=12||ZoneCount("0")!=0)
            throw new InvalidOperationException("Mystic Light LED count contract");
        foreach(var invalid in new[]{"","-1","129","1,5"}){
            try{ZoneCount(invalid);}catch(InvalidDataException){continue;}
            throw new InvalidOperationException("Invalid LED count accepted");
        }
        var api=new MsiApi((_,_,_,_,_)=>-103,
            (string _,uint _,out uint r,out uint g,out uint b)=>{r=255;g=128;b=0;return 0;},
            (string _,out string[] names)=>{names=["0:MB","3:JARGB1","3:JARGB2","invalid",":","-1:x"];return 0;},
            (string _,uint index,out string name,out string[] styles)=>{name="Header";styles=["Off","Steady"];return index==1?-102:0;});
        var areas=MsiZones(api,"MSI_MB","2",null).ToArray();
        if(!areas.Select(x=>x.Index).SequenceEqual([0u,3u])||areas.Any(x=>x.Type!="MSI_MB"||x.Solid!="Steady")||
            ApplyMsiZone(api,areas[0],(255,128,0),true,null)!=null||
            ApplyMsiZone(api,areas[1],(255,128,0),false,null)?.Contains("-103")!=true||
            MsiZones(api,"MSI_MB","300",null).Count()!=2||
            MsiZones(api with{Names=null},"MSI_MB","0",null).Any())
            throw new InvalidOperationException("Mystic Light board area or status contract");
        var unnamed=api with{
            Names=(string _,out string[] names)=>{names=[];return 0;},
            Info=(string _,uint index,out string name,out string[] styles)=>{name="Header";styles=["Off","NoAnimation","Direct All Sync"];return 0;},
            Style=(_,_,style)=>style=="NoAnimation"?0:-103,
            Set=(_,_,_,_,_)=>0
        };
        var headers=MsiZones(unnamed,"MSI_MB","3",null).ToArray();
        if(headers.Length!=3||headers.Any(z=>z.Solid!="NoAnimation")||ApplyMsiZone(unnamed,headers[0],(255,128,0),false,null)!=null)
            throw new InvalidOperationException("MSI board without individual LED names");
        int reads=0;
        var delayed=api with{
            Set=(_,_,_,_,_)=>0,
            Get=(string _,uint _,out uint r,out uint g,out uint b)=>{r=255;g=128;b=0;return ++reads==1?-2:0;}
        };
        if(ApplyMsiZone(delayed,areas[1],(255,128,0),false,null)!=null||reads!=2||
           ApplyMsiZone(delayed,areas[1],(0,0,0),false,null)==null)
            throw new InvalidOperationException("Mystic Light readback contract");
        if(ApplyMsiBatch(api,areas,(255,128,0),null,[]))
            throw new InvalidOperationException("MSI fallback repeated an already confirmed write");
        var supported=api with{
            Info=(string _,uint _,out string name,out string[] styles)=>{name="Header";styles=["Direct All Sync"];return 0;},
            Style=(_,_,_)=>throw new InvalidOperationException("Invalid MSI map reached SetLedStyle"),
            Sync=(string _,ref string[] _,int[] _,int[] _,int[] _)=>throw new InvalidOperationException("Invalid MSI map reached SetLedColorsSync")
        };
        void MustRejectBatch(MsiApi candidate,string type,string expected){
            var board=MsiZones(candidate,type,"2",null).ToArray();
            try{ApplyMsiBatch(candidate,board,(0,0,0),null,[]);}
            catch(InvalidOperationException e) when(e.Message.Contains(expected)){return;}
            throw new InvalidOperationException("Unexpected MSI direct capability or area map");
        }
        MustRejectBatch(supported with{Names=unnamed.Names},"MSI_MB","Имена LED отсутствуют");
        MustRejectBatch(supported,"MSI_MB","карту светодиодов");
        MustRejectBatch(supported with{Sync=null},"MSI_MB","поддержке режима");
        MustRejectBatch(supported,"MSI_DRAM","поддержке режима");
        Console.WriteLine("PASS: MSI_MB, FURY isolation, sparse LED areas, repair, readback, Direct All Sync eligibility and SDK rejection");
    }
}
