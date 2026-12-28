using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace F5.Shared;

// Authoring/simulation only. Intentionally incompatible with the signed v1 execution envelope.
/// <summary>Проверяет граф гостевого сценария и моделирует его на предоставленных наблюдениях без управления окнами.</summary>
public static class GuestScenarioGraph {
    /// <summary>Версия формата графа, ожидаемая при чтении сценария.</summary>
    public const int Schema=2;
    /// <summary>Максимальное число узлов в одном графе.</summary>
    public const int MaxNodes=12;
    /// <summary>Предел числа действий на одном маршруте по графу.</summary>
    public const int MaxActions=4;
    /// <summary>Предельная сумма тайм-аутов на одном маршруте в миллисекундах.</summary>
    public const int MaxPathTimeoutMs=60000;
    /// <summary>Максимальный размер данных графа в байтах.</summary>
    public const int MaxBytes=16384;
    /// <summary>Один шаг графа с условиями перехода к следующим шагам.</summary>
    public sealed record Node(string Id,string Kind,SignedGuestScenarios.Step? Element=null,int? TimeoutMs=null,string? Next=null,string? OnFailure=null,string? OnTimeout=null,string? WhenTrue=null,string? WhenFalse=null,string? Result=null);
    /// <summary>Редактируемое определение графа перед проверкой и подписанием.</summary>
    public sealed record Draft(int Schema,string Id,string Name,string Dialog,string Entry,Node[] Nodes);
    /// <summary>Наблюдаемое состояние интерфейса для проверки перехода.</summary>
    public sealed record Observation(string NodeId,string Outcome);
    /// <summary>Входные данные для пробного прохода по графу.</summary>
    public sealed record SimulationRequest(Draft Graph,Observation[] Observations);
    /// <summary>Запись о выборе перехода на конкретном шаге.</summary>
    public sealed record TraceStep(string NodeId,string Kind,string Outcome,string? Next);
    /// <summary>Результат пробного прохода и последовательность посещённых узлов.</summary>
    public sealed record Simulation(string State,string? WaitingFor,TraceStep[] Trace,int ActionCount,int TimeoutBudgetMs);
    /// <summary>Результат проверки структуры графа перед публикацией.</summary>
    public sealed record Validation(bool Valid,string? Error,int LongestActions,int LongestTimeoutMs);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=16};
    static readonly Regex IdPattern=new(@"\A[a-z0-9][a-z0-9-]{2,47}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static bool IdValid(string? id)=>id!=null&&IdPattern.IsMatch(id);
    static bool NameValid(string? name)=>name is {Length:>=1 and <=80}&&name.Trim()==name&&!name.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    static bool ElementValid(string dialog,SignedGuestScenarios.Step? e)=>e!=null&&e.Name!=null&&GuestScenarioCatalog.Canonical(dialog,e.Kind,e.Name)==e.Name;
    static string?[] Edges(Node n)=>n.Kind switch{"action"=>[n.Next,n.OnFailure,n.OnTimeout],"condition"=>[n.WhenTrue,n.WhenFalse],_=>[]};
    static Validation No(string error)=>new(false,error,0,0);
    /// <summary>Проверяет идентификаторы, допустимость действий, связи и ограничения размера графа.</summary>
    public static Validation Validate(Draft? g){
        if(g==null||g.Schema!=Schema||!IdValid(g.Id)||!NameValid(g.Name)||GuestScenarioCatalog.Find(g.Dialog)==null||!IdValid(g.Entry)||g.Nodes is not {Length:>=2 and <=MaxNodes})return No("Некорректный заголовок графа или число узлов.");
        var byId=new Dictionary<string,Node>(StringComparer.Ordinal);
        foreach(var n in g.Nodes){
            if(n==null||!IdValid(n.Id)||!byId.TryAdd(n.Id,n))return No("Некорректный или повторяющийся ID узла.");
            bool valid=n.Kind switch{
                "action"=>ElementValid(g.Dialog,n.Element)&&n.TimeoutMs is >=1000 and <=15000&&IdValid(n.Next)&&IdValid(n.OnFailure)&&IdValid(n.OnTimeout)&&n.WhenTrue==null&&n.WhenFalse==null&&n.Result==null,
                "condition"=>ElementValid(g.Dialog,n.Element)&&n.TimeoutMs==null&&n.Next==null&&n.OnFailure==null&&n.OnTimeout==null&&IdValid(n.WhenTrue)&&IdValid(n.WhenFalse)&&n.Result==null,
                "end"=>n.Element==null&&n.TimeoutMs==null&&n.Next==null&&n.OnFailure==null&&n.OnTimeout==null&&n.WhenTrue==null&&n.WhenFalse==null&&n.Result is "success" or "failure",
                _=>false};
            if(!valid)return No("Некорректные поля узла: "+n.Id);
        }
        if(!byId.TryGetValue(g.Entry,out var entry)||entry.Kind=="end")return No("Вход должен вести к действию или условию.");
        foreach(var n in g.Nodes){
            var edges=Edges(n);
            if(edges.Any(x=>x==null||!byId.ContainsKey(x)))return No("Связь с отсутствующим узлом: "+n.Id);
            // Opening a child dialog is terminal in the existing safe FlaUI adapter.
            if(n.Kind=="action"&&n.Element!.Kind=="button"&&edges.Any(x=>byId[x!].Kind!="end"))return No("После открытия дочернего окна допускается только завершение.");
        }
        var active=new HashSet<string>();var visited=new HashSet<string>();var memo=new Dictionary<string,(int Actions,int Timeout)>();
        bool Walk(string id,out (int Actions,int Timeout) budget){
            budget=default;if(active.Contains(id))return false;if(memo.TryGetValue(id,out budget))return true;
            active.Add(id);visited.Add(id);var n=byId[id];
            int a=0,ms=0;
            foreach(var next in Edges(n)){if(!Walk(next!,out var b))return false;a=Math.Max(a,b.Actions);ms=Math.Max(ms,b.Timeout);}
            if(n.Kind=="action"){a++;ms+=n.TimeoutMs!.Value;}
            active.Remove(id);budget=(a,ms);memo[id]=budget;return true;
        }
        if(!Walk(g.Entry,out var longest))return No("Циклы пока не разрешены.");
        if(visited.Count!=g.Nodes.Length)return No("Все узлы должны быть достижимы от входа.");
        if(longest.Actions>MaxActions||longest.Timeout>MaxPathTimeoutMs)return No("Превышен бюджет действий или таймаутов.");
        if(!g.Nodes.Any(n=>n.Kind=="action"))return No("Нужно хотя бы одно действие.");
        // Reject repeated actions on any individual route, while permitting mutually exclusive paths.
        bool Repeated(string id,HashSet<string> prior){
            var n=byId[id];var next=new HashSet<string>(prior,StringComparer.Ordinal);
            if(n.Kind=="action"&&!next.Add(n.Element!.Kind+":"+n.Element.Name))return true;
            return Edges(n).Any(x=>Repeated(x!,next));
        }
        if(Repeated(g.Entry,new(StringComparer.Ordinal)))return No("Действие повторяется на одном пути.");
        return new(true,null,longest.Actions,longest.Timeout);
    }
    static void Unique(JsonElement e){
        if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject()){if(!names.Add(p.Name))throw new InvalidDataException("Duplicate property");Unique(p.Value);}}
        else if(e.ValueKind==JsonValueKind.Array)foreach(var x in e.EnumerateArray())Unique(x);
    }
    /// <summary>Прочитывает типизированное описание графа из переданных данных.</summary>
    public static T Read<T>(byte[] bytes){
        if(bytes.Length is <1 or >MaxBytes)throw new InvalidDataException("Invalid graph size");
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=16});Unique(doc.RootElement);
        return JsonSerializer.Deserialize<T>(bytes,Json)??throw new InvalidDataException("Empty graph");
    }
    /// <summary>Проигрывает переходы по наблюдениям и возвращает журнал без исполнения действий в системе.</summary>
    public static Simulation Simulate(Draft graph,Observation[] observations){
        var validation=Validate(graph);if(!validation.Valid)throw new InvalidDataException(validation.Error);
        if(observations==null||observations.Length>MaxNodes)throw new InvalidDataException("Invalid observations");
        var byId=graph.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var supplied=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var o in observations){
            if(o==null||o.NodeId==null||!byId.TryGetValue(o.NodeId,out var n)||!supplied.TryAdd(o.NodeId,o.Outcome)||!(n.Kind=="condition"&&o.Outcome is "true" or "false"||n.Kind=="action"&&o.Outcome is "success" or "failure" or "timeout"))throw new InvalidDataException("Invalid observation");
        }
        var trace=new List<TraceStep>();string id=graph.Entry;int actions=0,ms=0;
        Simulation Finish(string state,string? waiting){
            if(supplied.Keys.Any(k=>!trace.Any(t=>t.NodeId==k)))throw new InvalidDataException("Observation outside simulated route");
            return new(state,waiting,trace.ToArray(),actions,ms);
        }
        while(true){
            var n=byId[id];
            if(n.Kind=="end"){trace.Add(new(id,n.Kind,n.Result!,null));return Finish(n.Result!,null);}
            if(!supplied.TryGetValue(id,out var outcome))return Finish("awaiting-observation",id);
            if(n.Kind=="action"){actions++;ms+=n.TimeoutMs!.Value;}
            var next=n.Kind=="condition"?(outcome=="true"?n.WhenTrue:n.WhenFalse):outcome switch{"success"=>n.Next,"failure"=>n.OnFailure,_=>n.OnTimeout};
            trace.Add(new(id,n.Kind,outcome,next));id=next!;
        }
    }
    /// <summary>Проверяет корректные переходы и отклонение ошибочных графов.</summary>
    public static void SelfTest(){
        var graph=new Draft(2,"sound-graph","Проверка","sound","check",[
            new("check","condition",new("tab","Запись"),WhenTrue:"recording",WhenFalse:"failed"),
            new("recording","action",new("tab","Запись"),5000,Next:"properties",OnFailure:"failed",OnTimeout:"failed"),
            new("properties","action",new("button","Свойства"),5000,Next:"done",OnFailure:"failed",OnTimeout:"failed"),
            new("done","end",Result:"success"),new("failed","end",Result:"failure")]);
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Scenario graph contract failed");}
        foreach(var (dialog,tab) in new[]{("sound","Воспроизведение"),("sound","Запись"),("mouse","Параметры указателя")}){
            var preset=new Draft(2,"device-graph","Проверка",dialog,"open",[
                new("open","action",new("tab",tab),5000,Next:"done",OnFailure:"failed",OnTimeout:"failed"),
                new("done","end",Result:"success"),new("failed","end",Result:"failure")]);
            foreach(var outcome in new[]{"success","failure","timeout"}){
                var route=Simulate(preset,[new("open",outcome)]);
                Assert(route is {ActionCount:1,TimeoutBudgetMs:5000}&&route.Trace.Length==2&&
                    route.Trace[0].Outcome==outcome&&route.State==(outcome=="success"?"success":"failure"));
            }
        }
        Assert(Validate(graph) is {Valid:true,LongestActions:2,LongestTimeoutMs:10000});
        Assert(Simulate(graph,[]).WaitingFor=="check");
        Assert(Simulate(graph,[new("check","false")]).State=="failure");
        Assert(Simulate(graph,[new("check","true"),new("recording","timeout")]) is {State:"failure",ActionCount:1});
        Assert(Simulate(graph,[new("check","true"),new("recording","success"),new("properties","success")]) is {State:"success",ActionCount:2,TimeoutBudgetMs:10000});
        Draft Change(int i,Node node){var nodes=graph.Nodes.ToArray();nodes[i]=node;return graph with{Nodes=nodes};}
        Assert(!Validate(Change(1,graph.Nodes[1] with{Next="check"})).Valid);
        Assert(!Validate(Change(1,graph.Nodes[1] with{OnTimeout="missing"})).Valid);
        Assert(!Validate(Change(2,graph.Nodes[2] with{Next="recording"})).Valid);
        Assert(!Validate(Change(1,graph.Nodes[1] with{TimeoutMs=16000})).Valid);
        Assert(!Validate(graph with{Nodes=[..graph.Nodes,new("unused","end",Result:"success")]}).Valid);
        Assert(!Validate(Change(1,graph.Nodes[1] with{Element=new("button","Применить")})).Valid);
        Assert(!Validate(Change(2,graph.Nodes[2] with{Element=new("tab","Запись")})).Valid);
        bool rejected=false;try{Simulate(graph,[new("check","false"),new("recording","success")]);}catch(InvalidDataException){rejected=true;}Assert(rejected);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(graph,Json);Assert(Validate(Read<Draft>(bytes)).Valid);
        rejected=false;try{SignedGuestScenarios.ReadDraft(bytes);}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}Assert(rejected);
        Console.WriteLine("PASS: scenario graph validation, DAG, bounded paths, synthetic branch simulation and v1 separation");
    }
}
