namespace F5.Shared;

/// <summary>Только программное состояние стандартных аудиоэндпоинтов; без уровня сигнала, PCM и идентификаторов пользователей.</summary>
public record AudioEndpointState(bool Muted,int Volume);
public record AudioEndpointReport(DateTimeOffset At,AudioEndpointState? Output,AudioEndpointState? Microphone);
public record AudioStatusView(bool Enabled,string State,DateTimeOffset? At,AudioEndpointState? Output,AudioEndpointState? Microphone);
public record AudioStatusRequest(bool Enabled,bool Confirmed);
public static class AudioStatusPolicy {
    public static bool Valid(AudioEndpointReport? r,DateTimeOffset now)=>r!=null&&r.At!=default&&r.At>=now.AddMinutes(-2)&&r.At<=now.AddMinutes(2)&&
        (r.Output==null||r.Output.Volume is >=0 and <=100)&&(r.Microphone==null||r.Microphone.Volume is >=0 and <=100);
}
