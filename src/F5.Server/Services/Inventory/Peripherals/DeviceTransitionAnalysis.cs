using F5.Shared;

// Server reads only station/category UTC-minute totals, never raw transitions.
// A candidate is a planned local check, not a fault or a guest behavior assessment.
internal sealed class DeviceTransitionAnalysis(DeviceUseStore.Station station,Dictionary<(string,string),long> acknowledged){
    readonly int[] presses=new int[DeviceTransitions.Controls.Length],releases=new int[DeviceTransitions.Controls.Length],
        rapid=new int[DeviceTransitions.Controls.Length],drops=new int[DeviceTransitions.Controls.Length],
        rapidMinutes=new int[DeviceTransitions.Controls.Length],dropMinutes=new int[DeviceTransitions.Controls.Length],freshPresses=new int[DeviceTransitions.Controls.Length],
        freshRapid=new int[DeviceTransitions.Controls.Length],freshDrops=new int[DeviceTransitions.Controls.Length],freshCovered=new int[DeviceTransitions.Controls.Length],
        freshRapidMinutes=new int[DeviceTransitions.Controls.Length],freshDropMinutes=new int[DeviceTransitions.Controls.Length];
    readonly long[] evidence=new long[DeviceTransitions.Controls.Length];
    int samples,covered,minutes;
    long latest;
    internal void Add(long minute,DeviceTransitionMinute report){
        if(!DeviceTransitions.Valid(report)||report.CoveredMilliseconds<=0)return;
        samples+=report.Samples;covered+=report.CoveredMilliseconds;minutes++;latest=Math.Max(latest,minute*60000);
        for(int i=0;i<presses.Length;i++){
            presses[i]+=report.Presses[i];releases[i]+=report.Releases[i];rapid[i]+=report.Rapid[i];drops[i]+=report.HoldDrops[i];
            if(report.Rapid[i]>0)rapidMinutes[i]++;
            if(report.HoldDrops[i]>0)dropMinutes[i]++;
            var key="transition-"+DeviceTransitions.Controls[i];
            if(minute*60000<=acknowledged.GetValueOrDefault((station.Id,key)))continue;
            // Small fragments are visible in totals, but do not support a warning.
            if(report.CoveredMilliseconds<3000||report.Samples<100)continue;
            freshCovered[i]+=report.CoveredMilliseconds;freshPresses[i]+=report.Presses[i];freshRapid[i]+=report.Rapid[i];freshDrops[i]+=report.HoldDrops[i];
            if(report.Rapid[i]>0){freshRapidMinutes[i]++;evidence[i]=minute*60000;}
            if(report.HoldDrops[i]>0)freshDropMinutes[i]++;
        }
    }
    internal void Finish(){
        if(minutes==0)return;
        station.TransitionCoverage=new(samples,covered,minutes,latest);
        for(int i=0;i<presses.Length;i++){
            var control=DeviceTransitions.Controls[i];
            station.Transitions.Add(new(control,presses[i],releases[i],rapid[i],drops[i],rapidMinutes[i],dropMinutes[i]));
            bool recurrent=freshCovered[i]>=60000&&freshPresses[i]>=20&&
                (freshRapidMinutes[i]>=3&&freshRapid[i]>=3&&freshRapid[i]*100L>=freshPresses[i]*5L||freshDropMinutes[i]>=3&&freshDrops[i]>=3);
            if(!recurrent)continue;
            station.Alerts.Add(new("transition-"+control,"planned",
                $"Повторяющийся признак по выборочным замерам: быстрых возвратов {freshRapid[i]} в {freshRapidMinutes[i]} мин., возможных срывов удержания {freshDrops[i]} в {freshDropMinutes[i]} мин. Это может быть обычный ввод. Проверьте устройство локальным тестом.",evidence[i]));
        }
    }
}
