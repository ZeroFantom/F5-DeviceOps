using F5.Shared;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using G=F5.Shared.GuestScenarioGraph;
using Step=F5.Shared.SignedGuestScenarios.Step;

var json=new JsonSerializerOptions(JsonSerializerDefaults.Web){
    WriteIndented=true,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
    Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
};
static void Check(bool value,string name){if(!value)throw new InvalidDataException(name);}
var create=args.SequenceEqual(new[]{"--create"});
Check(create || args.Length==0,"Usage: Verify [--create]");
void Write<T>(string file,T item){
    if(!create)return;
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write);
    JsonSerializer.Serialize(stream,item,json);
}

GuestScenarioCatalog.SelfTest();
G.SelfTest();
var pilot=Assembly.Load("F5.Agent").GetType("F5.AgentInternal.GuestAppPilot",true)!;
object? Invoke(string method,params object[] values)=>pilot.GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,values);
Invoke("SelfTest");
int routes=0,waiting=0,positive=0,failed=0;
void Graph(string id,string dialog,string title,string ru,string en,bool props){
    var nodes=new List<G.Node>();
    void Branch(string lang,string tab,string button,string other){
        var t=new Step("tab",tab);var b=new Step("button",button);
        nodes.Add(new("find-"+lang,"condition",t,WhenTrue:"select-"+lang,WhenFalse:other));
        nodes.Add(new("select-"+lang,"action",t,5000,props?"visible-"+lang:"done","failed","timed-out"));
        if(props){
            nodes.Add(new("visible-"+lang,"condition",b,WhenTrue:"open-"+lang,WhenFalse:"missing"));
            nodes.Add(new("open-"+lang,"action",b,5000,"done","failed","timed-out"));
        }
    }
    Branch("ru",ru,"Свойства","find-en");
    Branch("en",en,"Properties","missing");
    foreach(var state in new[]{"done","failed","missing","timed-out"})
        nodes.Add(new(state,"end",Result:state=="done"?"success":"failure"));
    var expected=new G.Draft(2,id,title,dialog,"find-ru",nodes.ToArray());
    string path="graphs/"+id+".json";
    Write(path,expected);
    var graph=G.Read<G.Draft>(File.ReadAllBytes(path));
    var valid=G.Validate(graph);
    int limit=props?2:1;
    Check(valid.Valid&&valid.LongestActions==limit&&valid.LongestTimeoutMs==limit*5000,id+": "+valid.Error);
    Check(JsonSerializer.Serialize(expected,json)==JsonSerializer.Serialize(graph,json),id+": unexpected graph");
    int before=routes;
    // The simulator stops at every unobserved node. Enumerate both condition outcomes
    // and all action outcomes independently of simulation's chosen edges.
    void Explore(string at,G.Observation[] observations,int actions){
        var n=nodes.Single(x=>x.Id==at);
        var simulation=G.Simulate(graph,observations);
        Check(simulation.ActionCount==actions&&simulation.TimeoutBudgetMs==actions*5000,id+": action budget");
        if(n.Kind=="end"){
            Check(simulation.State==n.Result&&simulation.Trace.Last().NodeId==at,id+": terminal node");
            if(n.Result=="success"){positive++;Check(actions==limit,id+": incomplete path");}else failed++;
            routes++;
            return;
        }
        waiting++;
        Check(simulation.State=="awaiting-observation"&&simulation.WaitingFor==at,id+": waiting state");
        void Follow(string outcome,string next)=>Explore(next,[..observations,new(at,outcome)],actions+(n.Kind=="action"?1:0));
        if(n.Kind=="condition"){Follow("true",n.WhenTrue!);Follow("false",n.WhenFalse!);}
        else{Follow("success",n.Next!);Follow("failure","failed");Follow("timeout","timed-out");}
    }
    Explore(graph.Entry,[],0);
    Check(routes-before==(props?13:7),id+": number of routes");
    Console.WriteLine($"PASS {path} | routes={routes-before}, maxActions={limit}, maxMs={limit*5000}");
}
Graph("playback-properties","sound","Звук — свойства выбранного устройства вывода","Воспроизведение","Playback",true);
Graph("recording-properties","sound","Звук — свойства выбранного микрофона","Запись","Recording",true);
Graph("mouse-hardware","mouse","Мышь — оборудование","Оборудование","Hardware",false);

int planCount=0,steps=0;
void Plan(string id,string kind,string app,string window,params string[] captions){
    string path="plans/"+id+".json";
    // Zero means no recorded timing. No synthetic process IDs, titles or coordinates.
    var expected=new RecordingPlan(app,captions.Select(name=>new RecordingStep(0,"button",name)).ToArray());
    Write(path,expected);
    var plan=G.Read<RecordingPlan>(File.ReadAllBytes(path));
    Check(RecordingProtocol.Replayable("application",plan),id+": Replayable");
    Check(JsonSerializer.Serialize(expected,json)==JsonSerializer.Serialize(plan,json),id+": plan changed");
    Check((bool)Invoke("Title",kind,window)!,id+": window");
    Check(!RecordingProtocol.Replayable("application",plan with{Steps=[new(0,"edit","text")]}),id+": edit field allowed");
    Check(!(bool)Invoke("Permitted",kind,"button","Установить обновление")!,id+": install action allowed");
    foreach(var s in plan.Steps){
        Check((bool)Invoke("Permitted",kind,s.Kind,s.Name)!,id+": "+s.Name);
        var page=Invoke("PageOf",kind,s.Name)!;
        var markers=(string[])page.GetType().GetProperty("Markers")!.GetValue(page)!;
        Check(markers.Length>0,id+": no destination marker");
        if(kind=="nvidia-app"){
            Check((bool)Invoke("Title",kind,"NVIDIA App")!&&!(bool)Invoke("Title",kind,"NVIDIA Installer")!,id+": frame titles");
            Check((bool)page.GetType().GetProperty("VerifyTabContent")!.GetValue(page)!,id+": tab content not verified");
            Check(plan.Steps.Length==1,id+": unexpected follow-up action");
            if(id=="nvidia-drivers")
                Check(markers.Contains("Проверить наличие обновлений")&&markers.Contains("Check for updates")&&
                    markers.Contains("Установлено - Драйвер GeForce Game Ready"),id+": driver markers");
            if(id=="nvidia-graphics")
                Check(markers.SequenceEqual(new[]{"Программные настройки","Program Settings"}),id+": graphics markers");
            if(id=="nvidia-system")
                Check(markers.SequenceEqual(new[]{"Моя система","My Rig","My System","Видеокарты и дисплеи","Graphics cards and displays"}),id+": system markers");
        }
        Console.WriteLine($"PASS {path} | {s.Name} → {string.Join(" / ",markers)}");
        steps++;
    }
    planCount++;
}
Plan("nvidia-drivers","nvidia-app","NVIDIA App","NVIDIA","Драйверы");
Plan("nvidia-graphics","nvidia-app","NVIDIA App","NVIDIA","Графика");
Plan("nvidia-system","nvidia-app","NVIDIA App","NVIDIA","Система");
Plan("ghub-settings","ghub","lghub","Logitech G HUB","Настройки");
Plan("steam-library","steam","steamwebhelper","Steam","Библиотека");
Plan("steam-downloads","steam","steamwebhelper","Настройки Steam","Загрузки");
Plan("ghub-updates","ghub","lghub","Logitech G HUB","Настройки","Обновления");
Plan("msi-mystic-light","msi","MSI Center","MSI Center","Функции","Mystic Light");
Console.WriteLine($"PASS graphs=3 routes={routes} success={positive} expectedFailure={failed} waiting={waiting} templates={planCount} permittedSteps={steps}");
Console.WriteLine("OFFLINE ONLY. No window access, real clicks, installation, signing, upload or publication.");
