namespace F5.Shared;

/// <summary>Станционный идентификатор экземпляра Windows, не глобальный серийный номер физического устройства.</summary>
public record PeripheralObservation(string Instance,string Kind,string Name,int? ErrorCode);
public record PeripheralSignal(bool? Mouse,bool? Keyboard,bool? Monitor,bool? Headset,bool GenericSpeakers=false);
public record PeripheralLink(string Kind,bool? Connected,DateTimeOffset Since);
public record PeripheralLinkReport(DateTimeOffset At,PeripheralLink[] Devices);
public record PeripheralPresenceSample(DateTimeOffset At,PeripheralObservation[] Devices,PeripheralSignal? Connections=null);
public record PeripheralPresenceChange(DateTimeOffset At,string Kind,PeripheralObservation Device);
public record PeripheralPresenceView(DateTimeOffset? At,string State,PeripheralObservation[] Devices,PeripheralPresenceChange[] Changes);
public static class PeripheralPresencePolicy {
    public static bool Valid(PeripheralPresenceSample? sample,DateTimeOffset now)=>sample!=null&&sample.At!=default&&sample.At>=now.AddMinutes(-5)&&sample.At<=now.AddMinutes(2)&&
        sample.Devices is {Length:<=128}&&sample.Devices.All(x=>x!=null&&x.Instance is {Length:64}&&x.Instance.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')&&
            x.Kind is ("mouse" or "keyboard" or "audio-endpoint" or "monitor")&&x.Name is {Length:>=1 and <=120}&&!string.IsNullOrWhiteSpace(x.Name)&&!x.Name.Any(char.IsControl)&&
            (x.ErrorCode==null||x.ErrorCode is >=0 and <=65535))&&sample.Devices.Select(x=>x.Instance).Distinct(StringComparer.Ordinal).Count()==sample.Devices.Length;
}
