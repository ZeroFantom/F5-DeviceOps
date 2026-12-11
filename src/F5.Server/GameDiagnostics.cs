using F5.Shared;
internal sealed record GameDiagnostic(string Key,string Name,string State,string Label,string[] Evidence,string Next);
internal static class GameDiagnostics {
    sealed record Rule(string Key,string Name,string[] Exact,string[] Ambiguous,string Next);
    static readonly Rule[] Rules=[
        new("roblox","Roblox",["Roblox","Roblox Player"],[],"Проверить клиент в пользовательском сеансе и штатный запуск."),
        new("pubg","PUBG: BATTLEGROUNDS",["PUBG","PUBG: BATTLEGROUNDS","PLAYERUNKNOWN'S BATTLEGROUNDS"],[],"Проверить файлы в Steam, затем сетевое подключение."),
        new("fortnite","Fortnite",["Fortnite"],[],"Проверить установку и файлы через Epic Games Launcher."),
        new("phasmophobia","Phasmophobia",["Phasmophobia"],[],"Проверить файлы в Steam и подключение к игровой сессии."),
        new("warzone","Call of Duty: Warzone",["Call of Duty: Warzone","Call of Duty®: Warzone","Warzone"],["Call of Duty","Call of Duty®","Call of Duty HQ","Call of Duty® HQ"],"В лаунчере проверить установленный пакет Warzone, состояние античита и сеть.")
    ];
    internal static InstalledGame? VersionEvidence(string key,PcSoftware? sample,DateTimeOffset now){
        if(sample==null||sample.At>now.AddMinutes(1)||now-sample.At>TimeSpan.FromHours(1))return null;
        var rule=Rules.SingleOrDefault(r=>r.Key==key);if(rule==null)return null;
        var launcher=key=="fortnite"?"Epic Games":key is ("pubg" or "phasmophobia")?"Steam":null;
        if(launcher==null)return null;
        var rows=sample.Games.Where(g=>g.Launcher==launcher&&rule.Exact.Contains(g.Name.Trim(),StringComparer.OrdinalIgnoreCase)).ToArray();
        if(rows.Length==0||rows.Any(g=>g.ProductId==null||g.BuildVersion==null||!GameManifestIdentity.Valid(g)))return null;
        var first=rows[0];if(rows.Any(g=>g.ProductId!=first.ProductId||g.BuildVersion!=first.BuildVersion))return null;
        if(key=="pubg"&&first.ProductId!="578080"||key=="phasmophobia"&&first.ProductId!="739630")return null;
        return first;
    }
    internal static GameDiagnostic[] Assess(PcSoftware? sample,DateTimeOffset now){
        var fresh=sample!=null&&sample.At<=now.AddMinutes(1)&&now-sample.At<=TimeSpan.FromHours(1);
        return Rules.Select(rule=>{
            if(!fresh)return new GameDiagnostic(rule.Key,rule.Name,"unknown","Нет свежего отчёта ПО",[],"Запустить проверку ПО; "+rule.Next);
            var games=sample!.Games.Where(g=>!string.IsNullOrWhiteSpace(g.Name)).ToArray();
            var exact=games.Where(g=>rule.Exact.Contains(g.Name.Trim(),StringComparer.OrdinalIgnoreCase)).ToArray();
            var ambiguous=games.Where(g=>rule.Ambiguous.Contains(g.Name.Trim(),StringComparer.OrdinalIgnoreCase)).ToArray();
            var manifest=exact.Any(g=>g.Launcher is "Steam" or "Epic Games");
            var state=manifest?"manifest":exact.Length+ambiguous.Length>0?"candidate":"not-detected";
            var evidence=exact.Concat(ambiguous).Select(g=>g.Name+" · "+g.Launcher+(string.IsNullOrWhiteSpace(g.Drive)?"":" · "+g.Drive)).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
            return new GameDiagnostic(rule.Key,rule.Name,state,state=="manifest"?"Обнаружен локальный манифест":state=="candidate"?"Кандидат; требуется подтверждение":"Не обнаружено в отчёте",evidence,rule.Next);
        }).ToArray();
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var sample=new PcSoftware(now,[],[new("PUBG: BATTLEGROUNDS","Steam","D:"),new("Call of Duty","Steam","D:"),new("Roblox Studio","Локальная папка (кандидат)","C:"),new("Fortnite","Epic Games","D:")],[]);
        var d=Assess(sample,now).ToDictionary(x=>x.Key,x=>x.State);
        if(d["pubg"]!="manifest"||d["warzone"]!="candidate"||d["roblox"]!="not-detected"||d["fortnite"]!="manifest"||d["phasmophobia"]!="not-detected"||Assess(sample,now.AddHours(2)).Any(x=>x.State!="unknown")||Assess(null,now).Any(x=>x.State!="unknown"))throw new Exception("Game diagnostics evidence classification failed");
        Console.WriteLine("PASS: Manager game evidence, ambiguous title, stale and missing report");
    }
}
