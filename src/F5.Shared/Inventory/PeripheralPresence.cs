using System.Text.Json.Serialization;
namespace F5.Shared;

/// <summary>Станционный идентификатор экземпляра Windows, не глобальный серийный номер физического устройства.</summary>
public record PeripheralObservation(string Instance,string Kind,string Name,int? ErrorCode,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? UsbIdentity=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool UsbHeadset=false);
/// <summary>Признаки подключения основных устройств с отдельной отметкой об обнаружении обычных динамиков.</summary>
public record PeripheralSignal(bool? Mouse,bool? Keyboard,bool? Monitor,bool? Headset,bool GenericSpeakers=false);
/// <summary>Состояние подключения одной категории устройств и момент его последнего изменения.</summary>
public record PeripheralLink(string Kind,bool? Connected,DateTimeOffset Since);
/// <summary>Сводка подключений по категориям периферии на момент опроса.</summary>
public record PeripheralLinkReport(DateTimeOffset At,PeripheralLink[] Devices);
/// <summary>Перечень обнаруженных экземпляров периферии и доступные сигналы об их подключении.</summary>
public record PeripheralPresenceSample(DateTimeOffset At,PeripheralObservation[] Devices,PeripheralSignal? Connections=null, bool RegistrationReady=false);
/// <summary>Запись об изменении состава периферии для одного экземпляра устройства.</summary>
public record PeripheralPresenceChange(DateTimeOffset At,string Kind,PeripheralObservation Device);
/// <summary>Текущее состояние периферии и история обнаруженных изменений для панели.</summary>
public record PeripheralPresenceView(DateTimeOffset? At,string State,PeripheralObservation[] Devices,PeripheralPresenceChange[] Changes);
/// <summary>Правила приёма отчётов о подключении периферии от станции.</summary>
public static class PeripheralPresencePolicy {
    /// <summary>Проверяет время опроса, уникальность идентификаторов, категории, имена и коды ошибок устройств.</summary>
    public static bool Valid(PeripheralPresenceSample? sample,DateTimeOffset now)=>sample!=null&&sample.At!=default&&sample.At>=now.AddMinutes(-5)&&sample.At<=now.AddMinutes(2)&&
        sample.Devices is {Length:<=128}&&sample.Devices.All(x=>x!=null&&x.Instance is {Length:64}&&x.Instance.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')&&
            (!x.UsbHeadset||sample.RegistrationReady&&x.Kind=="audio-endpoint")&&
            (x.UsbIdentity==null||sample.RegistrationReady&&(x.UsbHeadset||x.Kind is "mouse" or "keyboard" or "monitor")&&x.UsbIdentity is {Length:64}&&
              x.UsbIdentity.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9'))&&
            x.Kind is ("mouse" or "keyboard" or "audio-endpoint" or "monitor")&&x.Name is {Length:>=1 and <=120}&&!string.IsNullOrWhiteSpace(x.Name)&&!x.Name.Any(char.IsControl)&&
            (x.ErrorCode==null||x.ErrorCode is >=0 and <=65535))&&sample.Devices.Select(x=>x.Instance).Distinct(StringComparer.Ordinal).Count()==sample.Devices.Length;
}
