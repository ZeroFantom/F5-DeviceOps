using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    bool audioStatusEnabled;
    Task<AudioEndpointReport?>? audioStatusProbe;
    DateTimeOffset audioStatusSampled;
    async Task<AudioEndpointReport?> ReadEndpointStatus(){
        if(!audioStatusEnabled||exiting||DateTimeOffset.UtcNow-audioStatusSampled<TimeSpan.FromSeconds(20))return null;
        audioStatusSampled=DateTimeOffset.UtcNow;
        return await Task.Run(()=>{
            // Do not activate IAudioMeterInformation for background status. No audio level or samples.
            AudioEndpointState? Read(bool capture){
                var r=GuestAudio.Meter(capture,readPeak:false);
                return r==null?null:new(r.Muted,r.Volume);
            }
            return new AudioEndpointReport(DateTimeOffset.UtcNow,Read(false),Read(true));
        });
    }
}
