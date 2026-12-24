using F5.Shared;

// One pass over completed minutes in time order. No individual key events or
// sequences are retained. The counters reset at the last acknowledged finding.
internal sealed class DeviceUseAnalysis {
    readonly Sensor[] controls;
    readonly DeviceUseStore.Station station;
    internal DeviceUseAnalysis(DeviceUseStore.Station station,Dictionary<(string,string),long> dismissed){
        this.station=station;
        controls=DeviceUse.Controls.Append("mic").Select(name=>new Sensor(name,dismissed.GetValueOrDefault((station.Id,name)))).ToArray();
    }
    internal void Add(long minute,int samples,int[] down,int mic){
        if(samples is <1 or >12||down.Length!=DeviceUse.Controls.Length||down.Any(n=>n<0||n>samples))return;
        station.Samples+=samples;
        for(var i=0;i<down.Length;i++)controls[i].Add(minute,samples,down[i]);
        if(mic is 0 or 1)controls[^1].Add(minute,1,1-mic);
    }
    internal void Finish(){
        foreach(var sensor in controls)sensor.Publish(station);
    }

    sealed class Sensor(string name,long acknowledged){
        readonly bool keyboard=name.StartsWith("key-",StringComparison.Ordinal);
        // Modifiers are commonly held intentionally while walking or crouching.
        readonly int minimum=name is "key-ctrl" or "key-shift"?5:3;
        int total,down,affected,fresh;
        long first,last;
        int run,runSamples,episodes,longest,heldSamples,heldMinutes;
        int eligibleMinutes,eligibleSamples,eligibleDown;
        long previousFull,lastEpisodeEnd;
        internal void Add(long minute,int samples,int value){
            total+=samples;down+=value;
            bool full=(name=="mic"||samples>=10)&&samples==value;
            if(full)affected++;
            if(minute*60000<=acknowledged)return;
            if(full){
                if(fresh++==0)first=minute;
                last=minute;
            }
            if(!keyboard)return;
            if(!full||minute!=previousFull+1)EndRun();
            if(samples<10)return;
            eligibleMinutes++;eligibleSamples+=samples;eligibleDown+=value;
            if(full){run++;runSamples+=samples;previousFull=minute;}
        }
        void EndRun(){
            if(run>=minimum){
                // Cluster closely spaced runs into one episode. Missing minutes
                // break a run and can never count as observations.
                if(episodes==0||previousFull-run-lastEpisodeEnd>=15)episodes++;
                longest=Math.Max(longest,run);
                heldSamples+=runSamples;
                heldMinutes+=run;
                lastEpisodeEnd=previousFull;
            }
            run=runSamples=0;
        }
        internal void Publish(DeviceUseStore.Station row){
            if(total==0)return;
            EndRun();
            bool mic=name=="mic";
            row.Controls.Add(new(mic?"microphone":name,total,down,affected,episodes,longest));
            if(keyboard){
                if(episodes<3)return;
                // Compare with this key's ordinary play, excluding sustained runs.
                // High frequency on its own must never trigger a recommendation.
                var reference=eligibleSamples-heldSamples;
                var baseline=reference>0?(double)(eligibleDown-heldSamples)/reference:0;
                bool contrast=eligibleMinutes-heldMinutes>=20&&baseline<0.5;
                bool persistent=eligibleMinutes>=30&&eligibleDown==eligibleSamples;
                if(!contrast&&!persistent)return;
                var difference=contrast?$"В остальное время клавиша нажата в {baseline*100:0.#}% замеров.":
                    "Среди полных минут не было ни одного замера с отпущенной клавишей.";
                row.Alerts.Add(new(name,"planned",
                    $"Возможно залипание. Отдельных эпизодов за сутки · {episodes}. Самая длинная серия · {longest} мин. {difference} Проверьте возврат клавиши в локальном тесте.",
                    lastEpisodeEnd*60000));
                return;
            }
            if(fresh<3||last-first<15||!mic&&down<total*0.9)return;
            var priority=mic&&fresh>=10&&last-first>=30?"urgent":"planned";
            var reason=mic?$"В {fresh} минутах игры выход звука был доступен, а устройство записи по умолчанию не ответило. Проверьте гарнитуру и выбор входа.":
                $"В {fresh} минутах игры кнопка была нажата при каждом замере. Проверьте её возврат в локальном тесте.";
            row.Alerts.Add(new(name,priority,reason,last*60000));
        }
    }
}
