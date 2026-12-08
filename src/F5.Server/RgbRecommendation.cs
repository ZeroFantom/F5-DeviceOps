using F5.Shared;
internal sealed record RgbAdvice(string Key,string Name,bool Installed,string Recommendation,string Observation,string Control);
internal sealed record RgbAdviceView(RgbAdvice[] Controllers,string Note,OpenRgbDevice[]? OpenRgb=null,RgbRecoveryReport? Recovery=null);
internal static class RgbRecommendation {
    internal static RgbAdviceView Assess(PcSoftware? sample,Snapshot? snapshot,HardwareReading? hw,DateTimeOffset now){
        bool swFresh=sample!=null&&sample.At<=now.AddMinutes(1)&&now-sample.At<=TimeSpan.FromHours(1);
        bool invFresh=snapshot?.InventoryAt is {} at&&at<=now.AddMinutes(1)&&now-at<=TimeSpan.FromMinutes(15)&&snapshot.InventoryError==null;
        bool watchFresh=snapshot?.Rgb is {} w&&w.At<=now.AddMinutes(1)&&now-w.At<=TimeSpan.FromSeconds(90)&&RgbControllers.Valid(w,now);
        bool boardFresh=hw?.Sample.DetailedAt is {} dt&&dt<=now.AddMinutes(1)&&now-dt<=TimeSpan.FromMinutes(15)&&hw.At<=now.AddMinutes(1)&&now-hw.At<=TimeSpan.FromMinutes(3);
        bool logi=invFresh&&snapshot!.Devices.Any(d=>d.Class is "Mouse" or "Keyboard" or "HIDClass"&&d.Name.Contains("Logitech",StringComparison.OrdinalIgnoreCase));
        bool msi=boardFresh&&hw!.Sample.Board?.Contains("MSI",StringComparison.OrdinalIgnoreCase)==true||boardFresh&&hw!.Sample.Board?.Contains("Micro-Star",StringComparison.OrdinalIgnoreCase)==true;
        var active=watchFresh?snapshot!.Rgb!.Processes.Where(p=>p.State=="observed").Select(p=>p.Key).ToArray():[];
        string Name(string k)=>k switch{"ghub"=>"Logitech G HUB","msi"=>"MSI Center / Mystic Light","signalrgb"=>"SignalRGB","fury-ctrl"=>"Kingston FURY CTRL",_=>"OpenRGB"};
        string Control(string k)=>k switch{"ghub"=>"LED SDK · мышь (при наличии DLL и разрешений)","msi"=>"Mystic Light SDK · внутренние зоны","signalrgb"=>"Local API · яркость и вкл/выкл; может требовать Pro","fury-ctrl"=>"Ручное управление: публичный SDK не подтверждён",_=>"SDK · цвет выбранного устройства в Direct Mode (локальный PIN и разрешение RGB)"};
        var result=RgbControllers.Keys.Select(k=>{
            var installed=swFresh&&sample!.Components.Any(x=>x.Key==k&&x.State=="installed");
            var state=watchFresh?snapshot!.Rgb!.Processes.First(p=>p.Key==k).State:"unknown";
            var recommendation=k=="openrgb"&&watchFresh&&snapshot!.Rgb!.OpenRgb is {Length:>0} devices&&active.Length==1&&snapshot!.Rgb!.Processes.All(p=>p.Key=="openrgb"?p.State=="observed":p.State=="not-observed")&&state=="observed"?"OpenRGB SDK обнаружил "+devices.Length+" устройств; использовать этот контроллер после визуальной проверки":installed||state=="observed"?"Оставить установленный контроллер; проверить совместимость":k=="ghub"&&logi?"Рекомендуется для Logitech G с LIGHTSYNC":k=="msi"&&msi?"Рекомендуется для совместимых RGB-зон MSI":k=="fury-ctrl"?"Только при подтверждённой Kingston FURY RGB / HyperX RGB":k is "openrgb" or "signalrgb"?"Вариант для смешанного парка; сверить точные модели":"Нет подтверждённой необходимости";
            return new RgbAdvice(k,Name(k),installed,recommendation,state=="observed"?"Процесс в сеансе обнаружен":state=="not-observed"?"Процесс не обнаружен (не доказательство отказа)":"Нет свежего наблюдения",Control(k));
        }).ToArray();
        return new(result,active.Length>1?"Обнаружено несколько RGB-программ. Назначьте одного владельца на каждое устройство; не переключаем автоматически.":"Не устанавливаем вторую программу автоматически. Поддержка конкретной модели и физический результат требуют проверки.",watchFresh?snapshot!.Rgb!.OpenRgb:null,watchFresh?snapshot!.Rgb!.Recovery:null);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var snapshot=new Snapshot("PC","Windows",[new("Mouse","Logitech G502","OK")],null,InventoryAt:now);
        var result=Assess(null,snapshot,null,now);if(!result.Controllers.Single(x=>x.Key=="ghub").Recommendation.StartsWith("Рекомендуется")||Assess(null,snapshot,null,now.AddHours(1)).Controllers.Single(x=>x.Key=="ghub").Recommendation.StartsWith("Рекомендуется"))throw new Exception("RGB recommendation freshness failed");
    }
}
