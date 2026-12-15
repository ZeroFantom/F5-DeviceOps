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
    sealed record MsiApi(MsiSet Set,MsiGet Get,MsiNames? Names=null,MsiInfo? Info=null,MsiStyle? Style=null);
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
    static int ZoneCount(string text,bool hasAreaMap=false){
        if(!int.TryParse(text?.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n<0||n>128&&!hasAreaMap)
            throw new InvalidDataException("Mystic Light не вернул корректное число зон.");
        // For long addressable strips, use explicit area IDs only. Never
        // generate one SDK operation for every pixel of the strip.
        return n<=128?n:0;
    }

    // The vendor sample returns "area index:LED name". Several individual LEDs
    // on one ARGB header can have the same index. SetLedColor operates on areas.
    static SortedSet<uint> NamedAreas(string[]? names){
        var result=new SortedSet<uint>();
        foreach(var name in names??[]){
            if(name==null)continue;
            var colon=name.IndexOf(':');
            if(colon>0&&colon<name.Length-1&&uint.TryParse(name.AsSpan(0,colon).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)&&index<128)
                result.Add(index);
        }
        return result;
    }
    static string? SolidStyle(string[]? styles){
        foreach(var name in new[]{"No animation","Steady","Static","Static Color","Always On"})
            if(styles?.FirstOrDefault(style=>name.Equals(style,StringComparison.OrdinalIgnoreCase)) is {} supported)return supported;
        return null;
    }
    sealed record MsiZone(string Type,uint Index,string Name,string? Solid);
    static IEnumerable<MsiZone> MsiZones(MsiApi api,string type,string count,Func<bool>? permitted){
        RequirePermission(permitted);
        var names=api.Names!=null&&api.Names(type,out var raw)==0?NamedAreas(raw):[];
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
            if(api.Info!=null){
                int rc=api.Info(type,index,out var name,out var styles);
                if(rc==0){
                    if(!string.IsNullOrWhiteSpace(name))label+=" "+name.Trim();
                    solid=SolidStyle(styles);
                }else if(names.Count>0&&!names.Contains(index)){
                    if(rc is -101 or -102 or -103)continue;
                    throw new InvalidOperationException($"Mystic Light · {label} · опрос зоны · "+MsiError(rc));
                }
            }
            yield return new(type,index,label,solid);
        }
    }

    static string? ApplyMsiZone(MsiApi api,MsiZone zone,(byte R,byte G,byte B) c,bool repairOnly,Func<bool>? permitted){
        bool Matches(out int code){
            RequirePermission(permitted);
            code=api.Get(zone.Type,zone.Index,out var r,out var g,out var b);
            return code==0&&r==c.R&&g==c.G&&b==c.B;
        }
        if(repairOnly&&Matches(out _))return null;
        if(api.Style!=null&&zone.Solid!=null){
            RequirePermission(permitted);
            var mode=api.Style(zone.Type,zone.Index,zone.Solid);
            if(mode!=0)return "режим "+zone.Solid+" · "+MsiError(mode);
        }
        RequirePermission(permitted);
        int rc=api.Set(zone.Type,zone.Index,c.R,c.G,c.B);
        if(rc!=0)return "запись · "+MsiError(rc);
        for(int attempt=0;attempt<3;attempt++){
            if(attempt>0)Thread.Sleep(100);
            if(Matches(out rc))return null;
        }
        return rc==0?"прочитан другой цвет":"чтение · "+MsiError(rc);
    }

    public static string Msi(string hex,Func<bool>? permitted=null,bool repairOnly=false){
        RequirePermission(permitted);
        var c=ParseColor(hex);
        var h=Load("MysticLight_SDK_x64.dll");
        bool initialized=false;
        try{
            int rc=Export<MsiInit>(h,"MLAPI_Initialize")();
            if(rc!=0)throw new InvalidOperationException("Mystic Light · запуск · "+MsiError(rc));
            initialized=true;
            rc=Export<MsiDevices>(h,"MLAPI_GetDeviceInfo")(out var types,out var counts);
            if(rc!=0)throw new InvalidOperationException("Mystic Light · список устройств · "+MsiError(rc));
            if(types==null||counts==null||types.Length!=counts.Length||types.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Mystic Light вернул некорректный список устройств.");
            if(types.Length==0)throw new InvalidOperationException("Mystic Light не обнаружил устройств. Проверьте модуль в MSI Center.");
            var config=Path.Combine(Sdk,"msi-targets.txt");
            var allow=File.Exists(config)
                ?File.ReadAllLines(config).Select(MsiCategory).Where(x=>x.Length>0&&!x.StartsWith('#')).ToHashSet()
                :new HashSet<string>(BoardOnly){"DRAM"};
            var reserveMemory=F5.AgentInternal.RgbLocal.ReserveMemory(F5.AgentInternal.RgbLocal.Observe());
            var selected=Enumerable.Range(0,types.Length).Where(i=>TargetAllowed(types[i],reserveMemory,allow)).ToArray();
            if(selected.Length==0){
                var reason=reserveMemory&&types.Any(t=>allow.Contains(MsiCategory(t)))?"Память зарезервирована для FURY CTRL.":
                    File.Exists(config)?"Проверьте список msi-targets.txt.":"Нет поддерживаемых зон ПК.";
                throw new InvalidOperationException($"Mystic Light обнаружил {string.Join(", ",types)}. "+reason);
            }
            var api=new MsiApi(Export<MsiSet>(h,"MLAPI_SetLedColor"),Export<MsiGet>(h,"MLAPI_GetLedColor"),
                OptionalMsi<MsiNames>(h,"MLAPI_GetLedName"),OptionalMsi<MsiInfo>(h,"MLAPI_GetLedInfo"),OptionalMsi<MsiStyle>(h,"MLAPI_SetLedStyle"));
            var zones=selected.SelectMany(i=>MsiZones(api,types[i],counts[i],permitted)).DistinctBy(x=>(x.Type,x.Index)).ToArray();
            if(zones.Length==0)throw new InvalidOperationException($"Mystic Light не сообщил зон для {string.Join(", ",selected.Select(i=>types[i]))}. Проверьте подсветку платы в MSI Center.");
            var errors=new List<string>();
            foreach(var zone in zones)
                if(ApplyMsiZone(api,zone,c,repairOnly,permitted) is {} error)errors.Add(zone.Name+" · "+error);
            if(errors.Count>0)throw new InvalidOperationException($"Mystic Light · подтверждено {zones.Length-errors.Count}/{zones.Length}. "+string.Join(". ",errors.Take(8)));
            return $"Mystic Light SDK подтвердил чтением цвет {hex} для {zones.Length} зон ПК. "+string.Join(", ",zones.Take(8).Select(x=>x.Name))+
                (reserveMemory?" Память оставлена FURY CTRL.":"")+" Проверьте подсветку визуально.";
        }finally{
            try{if(initialized)OptionalMsi<MsiInit>(h,"MLAPI_Release")?.Invoke();}
            finally{NativeLibrary.Free(h);}
        }
    }

    static void MsiContractSelfTest(){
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
        int reads=0;
        var delayed=api with{
            Set=(_,_,_,_,_)=>0,
            Get=(string _,uint _,out uint r,out uint g,out uint b)=>{r=255;g=128;b=0;return ++reads==1?-2:0;}
        };
        if(ApplyMsiZone(delayed,areas[1],(255,128,0),false,null)!=null||reads!=2||
           ApplyMsiZone(delayed,areas[1],(0,0,0),false,null)==null)
            throw new InvalidOperationException("Mystic Light readback contract");
        Console.WriteLine("PASS: MSI_MB, FURY isolation, zero-based and sparse LED areas, repair, readback and SDK rejection");
    }
}
