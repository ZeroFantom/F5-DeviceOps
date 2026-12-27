namespace F5.Shared;

/// <summary>Результат наблюдения за процессом конкретного контроллера подсветки.</summary>
public record RgbProcess(string Key,string State);
/// <summary>Описание устройства OpenRGB с зонами, числом светодиодов и доступностью прямого управления.</summary>
public record OpenRgbDevice(string Name,string Vendor,int Type,int Leds,string Mode,string[] Zones,bool Direct,string? Target=null);
/// <summary>Версия и состояние SDK подсветки с признаком отсутствующей среды выполнения.</summary>
public record RgbSdkReport(string Key,string Version,string State,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]bool RuntimeMissing=false);
/// <summary>Последний результат проверки параметров подсветки G HUB на станции.</summary>
public record GHubLightingStatus(string State,DateTimeOffset At){
    /// <summary>Проверяет известное состояние G HUB и допустимость времени наблюдения.</summary>
    public bool Valid(DateTimeOffset now)=>At<=now.AddMinutes(2)&&At>DateTimeOffset.UnixEpoch&&
        State is "waiting" or "ready" or "applied" or "not-running" or "unverified" or "hidden" or "unsupported" or "blocked" or "uncertain";
}
/// <summary>Снимок процессов подсветки, обнаруженных устройств, SDK и попыток восстановления.</summary>
public record RgbWatch(DateTimeOffset At,RgbProcess[] Processes,OpenRgbDevice[]? OpenRgb=null,RgbRecoveryReport? Recovery=null,RgbSdkReport[]? Sdks=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    GHubLightingStatus? GhubSettings=null,bool SetupAvailable=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PcLightingReport? PcLighting=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PeripheralLight? Mouse=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PeripheralLight? Keyboard=null);
/// <summary>Проверяет структуру снимка подсветки и допустимые состояния каждого контроллера.</summary>
public static class RgbControllers {
    /// <summary>Ключи всех контроллеров, по которым станция должна сообщить результат наблюдения.</summary>
    public static readonly string[] Keys=["ghub","msi","signalrgb","fury-ctrl","openrgb"];
    static bool ValidSdks(RgbSdkReport[]? rows)=>rows==null||rows.Length is 1 or 2&&rows.Any(r=>r?.Key=="ghub")&&
        rows.All(r=>r!=null&&(!r.RuntimeMissing||r.Key=="ghub")&&r.Key is "ghub" or "msi"&&r.Version is {Length:>0 and <=24}&&Version.TryParse(r.Version,out _)&&
            r.State is "installed" or "manual" or "cached" or "missing" or "damaged" or "setup-required" or "unavailable")&&
        rows.Select(x=>x.Key).Distinct().Count()==rows.Length;
    /// <summary>Проверяет время отчёта, полноту перечня процессов, параметры устройств и сведения о восстановлении.</summary>
    public static bool Valid(RgbWatch? watch,DateTimeOffset now)=>watch==null||
        PeripheralLight.Valid(watch.Mouse,true,now)&&PeripheralLight.Valid(watch.Keyboard,false,now)&&
        OpenRgbMachine.Valid(watch.PcLighting)&&(watch.GhubSettings?.Valid(now)??true)&&ValidSdks(watch.Sdks)&&watch.At<=now.AddMinutes(2)&&watch.Processes is {Length:5}&&watch.Processes.All(p=>p!=null&&Keys.Contains(p.Key)&&p.State is ("observed" or "not-observed" or "unknown"))&&watch.Processes.Select(p=>p.Key).Distinct().Count()==5&&RgbRecoveryPolicy.Valid(watch.Recovery,now)&&(watch.OpenRgb==null||watch.OpenRgb.Length<=32&&watch.OpenRgb.All(d=>d!=null&&Safe(d.Name,160)&&Safe(d.Vendor,160)&&Safe(d.Mode,160)&&d.Leds is >=0 and <=4096&&d.Zones is {Length:<=64}&&d.Zones.All(z=>Safe(z,160))&&(d.Target==null||OpenRgbCommand.ValidTarget(d.Target)))&&watch.OpenRgb.Sum(d=>d.Name.Length+d.Vendor.Length+d.Mode.Length+d.Zones.Sum(z=>z.Length))<=24000);
    static bool Safe(string? s,int max)=>s!=null&&s.Length<=max&&!s.Any(char.IsControl);
}

/// <summary>Выбор режима SignalRGB с необязательной яркостью и явным подтверждением оператора.</summary>
public record SignalRgbRequest(string Mode,int? Brightness,bool Confirm);

/// <summary>Запрос смены цвета одного устройства OpenRGB, выбранного по идентификатору цели.</summary>
public record OpenRgbRequest(string Target,string Color,bool Confirm);
/// <summary>Проверяет параметры адресного управления устройством и готовность станции к передаче цвета.</summary>
public static class OpenRgbCommand {
    /// <summary>Идентификатор команды для одного устройства OpenRGB.</summary>
    public const string Kind="rgb-openrgb-device";
    /// <summary>Принимает идентификатор цели из 64 шестнадцатеричных цифр.</summary>
    public static bool ValidTarget(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    /// <summary>Проверяет запись цвета в формате #RRGGBB.</summary>
    public static bool ValidColor(string? s)=>s is {Length:7}&&s[0]=='#'&&s.Skip(1).All(Uri.IsHexDigit);
    /// <summary>Разбирает ключ устройства и цвет, разделённые двоеточием, и проверяет оба значения.</summary>
    public static bool Decode(string? value,out string target,out string color){
        target="";color="";if(value is not {Length:72}||value[64]!=':')return false;
        target=value[..64];color=value[65..];return ValidTarget(target)&&ValidColor(color);
    }
    /// <summary>Требует свежий снимок, допустимое сочетание контроллеров и единственное подходящее устройство с прямым управлением.</summary>
    public static bool Ready(RgbWatch? w,string? value,DateTimeOffset now){
        if(!Decode(value,out var key,out _)||w==null||w.At>now.AddMinutes(1)||now-w.At>TimeSpan.FromSeconds(90)||!RgbControllers.Valid(w,now)||w.OpenRgb==null||!w.Processes.All(p=>p.Key=="openrgb"?p.State=="observed":p.State=="not-observed"||p.Key=="ghub"&&w.PcLighting?.Mode=="openrgb"))return false;
        var matches=w.OpenRgb.Where(d=>d.Target==key).ToArray();return matches.Length==1&&matches[0].Direct&&matches[0].Leds>0&&
            (w.PcLighting==null||OpenRgbMachine.PcType(matches[0].Type));
    }
}

/// <summary>Состояние автоматического восстановления контроллера и число предпринятых попыток.</summary>
public record RgbRecoveryReport(string Controller,string State,int Attempts,DateTimeOffset At,bool Persistent=false);
/// <summary>Ограничивает автоматический перезапуск контроллеров и предотвращает одновременную работу конфликтующих программ.</summary>
public static class RgbRecoveryPolicy {
    /// <summary>Проверяет, поддерживает ли контроллер автоматический перезапуск.</summary>
    public static bool Supported(string? key)=>key is "ghub" or "openrgb";
    /// <summary>Проверяет ключ контроллера, время, число попыток и допустимость состояния восстановления.</summary>
    public static bool Valid(RgbRecoveryReport? r,DateTimeOffset now)=>r==null||Supported(r.Controller)&&r.Attempts is >=0 and <=2&&r.At!=default&&r.At<=now.AddMinutes(2)&&r.State is ("armed" or "observed" or "waiting" or "blocked" or "started" or "failed" or "limit" or "changed");
    /// <summary>Требует явное подтверждение отсутствия всех известных процессов управления подсветкой.</summary>
    public static bool Clear(RgbWatch watch,string key)=>RgbControllers.Keys.All(k=>watch.Processes.Any(p=>p.Key==k&&p.State=="not-observed"));
    /// <summary>Разрешает очередную попытку после 90 секунд отсутствия контроллера с учётом срока и лимита попыток.</summary>
    public static bool Due(DateTimeOffset? absent,DateTimeOffset now,DateTimeOffset next,int attempts)=>absent is {} a&&now-a>=TimeSpan.FromSeconds(90)&&now>=next&&attempts<2;
}
