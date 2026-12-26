namespace F5.Shared;

/// <summary>Наблюдение службы, не разрешение на обслуживание и не доказательство гостевой сессии.</summary>
public sealed record ClubSoftwareEvidence(string Product,bool Running);
/// <summary>Состояние локальной метки станции с идентификатором при подтверждённом наличии.</summary>
public sealed record StationStateObservation(string State,string? Marker=null);
/// <summary>Результат проверки клубного ПО, текущего и следующего состояния UWF и локальной метки.</summary>
public sealed record StationCompatibilityObservation(DateTimeOffset ObservedAt,bool ServiceScanComplete,ClubSoftwareEvidence[] Products,bool? UwfCurrent,bool? UwfNext,StationStateObservation? StationState=null,UpdatePersistenceContext? UpdateContext=null,bool UwfHistorySupported=false,UwfHistoryEvidence? UwfHistory=null);
/// <summary>Оценивает пригодность наблюдений станции для диагностики совместимости с инфраструктурой клуба.</summary>
public static class StationCompatibility {
    /// <summary>Распознаёт возможный клубный продукт по системному или отображаемому имени службы Windows.</summary>
    public static string? Product(string? serviceName,string? displayName){
        // Names are hints only: never infer a verified installation, billing or session state.
        foreach(var name in new[]{serviceName,displayName}){
            if(string.IsNullOrWhiteSpace(name)||name.Length>256)continue;
            var normalized=new string(name.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if(normalized.StartsWith("LANGAME",StringComparison.Ordinal))return "langame";
            if(normalized.StartsWith("GIZMO",StringComparison.Ordinal))return "gizmo";
            if(normalized.StartsWith("CCBOOT",StringComparison.Ordinal))return "ccboot";
        }
        return null;
    }
    /// <summary>Проверяет время отчёта, отсутствие дубликатов продуктов и согласованность полей защиты записи.</summary>
    public static bool Valid(StationCompatibilityObservation? value,DateTimeOffset now)=>
        value!=null&&value.ObservedAt>=now.AddMinutes(-10)&&value.ObservedAt<=now.AddMinutes(1)&&
        value.Products is {Length:<=3}&&value.Products.All(p=>p!=null&&p.Product is ("langame" or "gizmo" or "ccboot"))&&
        value.Products.Select(p=>p.Product).Distinct(StringComparer.Ordinal).Count()==value.Products.Length&&
        value.UwfCurrent.HasValue==value.UwfNext.HasValue&&ValidState(value.StationState)&&
        (value.UpdateContext==null||value.UpdateContext.Valid())&&
        (value.UwfHistory==null||value.UwfHistorySupported&&value.UwfHistory.Valid(value.UpdateContext,now));
    /// <summary>Проверяет соответствие значения метки заявленному состоянию станции.</summary>
    public static bool ValidState(StationStateObservation? value)=>value==null||
        (value.State=="marker-present"&&Guid.TryParseExact(value.Marker,"N",out var marker)&&value.Marker==marker.ToString("N"))||
        (value.State is ("not-configured" or "unavailable" or "foreign-marker")&&value.Marker==null);
    /// <summary>Проверяет пригодность отчёта для текущей оценки в пределах трёх минут с момента наблюдения.</summary>
    public static bool Fresh(StationCompatibilityObservation? value,DateTimeOffset now)=>Valid(value,now)&&value!.ObservedAt>=now.AddMinutes(-3);
    /// <summary>Определяет состояние фильтра записи UWF по свежему отчёту, сохраняя неопределённость для других средств защиты.</summary>
    public static string Protection(StationCompatibilityObservation? value,DateTimeOffset now)=>
        !Fresh(value,now)?"unknown":value!.UwfCurrent==true?"uwf-enabled":value.UwfCurrent==false?"uwf-disabled-other-unknown":"unknown";
    /// <summary>Проверяет распознавание клубных продуктов и оценку защиты при неполных или устаревших данных.</summary>
    public static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var sample=new StationCompatibilityObservation(now,true,[new("langame",true),new("gizmo",false)],false,true);
        if(!Valid(sample,now)||Protection(sample,now)!="uwf-disabled-other-unknown"||Protection(sample with{UwfCurrent=true},now)!="uwf-enabled"||
            Protection(sample with{ObservedAt=now.AddMinutes(-4)},now)!="unknown"||Valid(sample with{UwfNext=null},now)||
            Valid(sample with{Products=[new("langame",true),new("langame",false)]},now)||Valid(sample with{Products=[new("other",true)]},now)||
            !Valid(sample with{StationState=new("marker-present",Guid.NewGuid().ToString("N"))},now)||
            Valid(sample with{StationState=new("marker-present","invalid")},now)||Valid(sample with{StationState=new("unavailable","unexpected")},now)||
            Product("LANGAME Client",null)!="langame"||Product(null,"Gizmo Service")!="gizmo"||Product("CCBootClient",null)!="ccboot"||Product("not-gizmo",null)!=null)
            throw new InvalidOperationException("Station compatibility observation contract");
        Console.WriteLine("PASS: compatibility observations, freshness, classification and unknown protection");
    }
}
