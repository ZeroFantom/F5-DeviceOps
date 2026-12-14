using F5.Shared;

// LocalSystem owns both the policy values and the saved exceptions. A club update
// changes the return value underneath an exception without touching its registry value.
static class BrowserPolicy {
    internal record Rule(string Key,string Club,string Desired);
    static string FileName=>Path.Combine(Operations.Root,"browser-overrides.json");
    static readonly object Gate=new();
    static DateTimeOffset nextCheck;
    static int Number(string state)=>state switch{"forced"=>2,"disabled"=>1,"normal"=>0,_=>throw new InvalidDataException("Неизвестный режим браузера.")};
    static Rule[] Load(){
        if(!File.Exists(FileName))return [];
        LauncherWorkflow.RequireOrdinaryFile(FileName);
        var rules=InstallerProtocol.Read<Rule[]>(FileName);
        if(rules is not {Length:<=4}||rules.Select(x=>x.Key).Distinct().Count()!=rules.Length)throw new InvalidDataException();
        foreach(var r in rules){
            if(!BrowserModes.Browsers.Any(b=>b.Key==r.Key))throw new InvalidDataException();
            _=Number(r.Club);_=Number(r.Desired);
        }
        return rules;
    }
    internal static bool LegacyLocked()=>Load().Any(x=>x.Key is "edge" or "chrome");
    static BrowserMode[] Merge(BrowserMode[] observed,Rule[] rules)=>observed.Select(b=>{
        var rule=rules.FirstOrDefault(x=>x.Key==b.Key);
        return b with{Override=rule?.Desired,ClubState=rule?.Club??b.State};
    }).ToArray();
    internal static BrowserMode[] Report(){
        lock(Gate){
            var observed=BrowserModes.Read();
            try{return Merge(observed,Load());}catch{return observed;}
        }
    }
    static (Rule[] Rules,Dictionary<string,int> Write) Plan(BrowserMode[] rows,BrowserChange[] changes,bool club){
        if(!BrowserModes.CanOverride(rows,changes))throw new InvalidOperationException("Состояние выбранных браузеров не подтверждено.");
        var rules=new List<Rule>();
        var write=new Dictionary<string,int>();
        foreach(var b in rows){
            var change=changes.FirstOrDefault(c=>c.Key==b.Key);
            var baseline=club&&change!=null?change.State:b.ClubState!;
            var desired=club||change==null?b.Override:change.State=="inherit"?null:change.State;
            if(desired!=null)rules.Add(new(b.Key,baseline,desired));
            if(change!=null&&b.State!=(desired??baseline))write.Add(b.Key,Number(desired??baseline));
        }
        return (rules.ToArray(),write);
    }
    internal static string Club(string scope,int value)=>Change(BrowserModes.Browsers
        .Where(b=>scope=="all"||scope==b.Key||scope=="legacy"&&b.Key is "chrome" or "edge")
        .Select(b=>new BrowserChange(b.Key,BrowserModes.State(value))).ToArray(),true);
    internal static string Change(BrowserChange[]? changes,bool club=false){
        lock(Gate){
            if(!BrowserModes.ValidChanges(changes))throw new InvalidDataException();
            var old=Load();
            var rows=Merge(BrowserModes.Read(),old);
            var plan=Plan(rows,changes!,club);
            if(plan.Write.Count>0)Operations.Browser(0,scope:"selected",values:plan.Write);
            try{InstallerProtocol.Write(FileName,plan.Rules);}
            catch{
                if(plan.Write.Count>0)Operations.Browser(0,scope:"selected",values:rows.Where(b=>plan.Write.ContainsKey(b.Key)).ToDictionary(b=>b.Key,b=>Number(b.State)));
                throw;
            }
            var summary=string.Join(", ",changes!.Select(c=>c.Key+" · "+(c.State switch{"forced"=>"инкогнито","disabled"=>"без инкогнито","normal"=>"обычный",_=>"по клубу"})));
            return (club?"Политика клуба. Индивидуальные исключения сохранены. ":"Индивидуальные режимы. ")+summary+". Перезапустите браузеры для применения.";
        }
    }
    internal static void Reconcile(){
        lock(Gate){
            if(DateTimeOffset.UtcNow<nextCheck)return;
            nextCheck=DateTimeOffset.UtcNow.AddMinutes(1);
            var rules=Load();
            if(rules.Length==0)return;
            var rows=Merge(BrowserModes.Read(),rules);
            List<Exception> errors=[];
            foreach(var b in rows.Where(b=>b.Override!=null&&b.State!="unknown"&&b.Override!=b.State)){
                try{Operations.Browser(0,scope:b.Key,values:new(){{b.Key,Number(b.Override!)}});}
                catch(Exception e){errors.Add(e);}
            }
            if(errors.Count!=0)throw new AggregateException(errors);
        }
    }
    internal static void SelfTest(){
        var rows=BrowserModes.Browsers.Select(b=>new BrowserMode(b.Key,"normal")).ToArray();
        var a=Plan(Merge(rows,[]),[new("edge","forced"),new("chrome","disabled")],false);
        if(a.Write["edge"]!=2||a.Write["chrome"]!=1||a.Rules.Length!=2)throw new Exception("Override selection");
        var observed=rows.Select(b=>b with{State=BrowserModes.State(a.Write.GetValueOrDefault(b.Key))}).ToArray();
        var b=Plan(Merge(observed,a.Rules),[new("chrome","forced"),new("firefox","forced")],true);
        if(b.Write.ContainsKey("chrome")||b.Write["firefox"]!=2)throw new Exception("Override protection");
        var c=Plan(Merge(observed,b.Rules),[new("chrome","inherit")],false);
        if(c.Write["chrome"]!=2||c.Rules.Single().Key!="edge"||BrowserModes.ValidChanges([new("edge","normal"),new("edge","forced")]))throw new Exception("Restore club mode");
    }
}
