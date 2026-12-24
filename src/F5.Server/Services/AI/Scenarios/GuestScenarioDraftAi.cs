using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Opt-in, local-only authoring assistant. Output is an unsigned proposal, never a job.
internal static class GuestScenarioDraftAi {
    static readonly HttpClient Http=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri("http://127.0.0.1:1234/"),Timeout=TimeSpan.FromSeconds(25)};
    static SemaphoreSlim Gate=>LocalAiRequestGate.Gate;
    internal sealed record Request(string Dialog,string Goal);
    static string? Model(){
        var value=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.ScenarioAiModel);
        return value is {Length:>=1 and <=160}&&value.Trim()==value&&!value.Any(char.IsControl)?value:null;
    }
    internal static bool Enabled=>Model()!=null;
    internal static bool Valid(Request? req)=>req!=null&&GuestScenarioCatalog.Find(req.Dialog)!=null&&req.Goal is {Length:>=3 and <=400}&&req.Goal.Trim()==req.Goal&&!req.Goal.Any(char.IsControl);
    internal static SignedGuestScenarios.Step[] Options(string dialog){
        var d=GuestScenarioCatalog.Find(dialog);
        return d==null?[]:[..d.Tabs.Select(x=>new SignedGuestScenarios.Step("tab",x)),..d.Buttons.Select(x=>new SignedGuestScenarios.Step("button",x))];
    }
    // A strict object containing only indices into the selected dialog's immutable catalog.
    internal static SignedGuestScenarios.Step[]? Parse(string? raw,string dialog){
        if(raw==null||raw.Length>1024)return null;
        try{
            using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=4});
            var o=doc.RootElement;
            if(o.ValueKind!=JsonValueKind.Object||o.EnumerateObject().Count()!=1||!o.TryGetProperty("steps",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>GuestScenarioCatalog.MaxSteps)return null;
            var options=Options(dialog);var result=new List<SignedGuestScenarios.Step>();var seen=new HashSet<int>();
            foreach(var v in list.EnumerateArray()){
                if(v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out int id)||id<1||id>options.Length||!seen.Add(id))return null;
                result.Add(options[id-1]);
            }
            if(result.Count==0)return [];
            var now=DateTimeOffset.UtcNow;
            return SignedGuestScenarios.Valid(new(1,"ai-preview","Черновик",dialog,now,now.AddDays(1),result.ToArray()))?result.ToArray():null;
        }catch(JsonException){return null;}
    }
    internal static async Task<IResult> Suggest(Request req,CancellationToken ct){
        if(!Valid(req))return Results.BadRequest(new{error="Выберите окно и опишите задачу (3–400 символов)."});
        var model=Model();if(model==null)return Results.Json(new{error="Локальный AI редактора не настроен."},statusCode:503);
        if(!await Gate.WaitAsync(0,ct))return Results.Json(new{error="Модель занята. Повторите после завершения текущего запроса."},statusCode:429);
        try{
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(25));
            const string system="Предложи минимальную последовательность навигации в выбранном системном окне. Используй только номера из каталога, не повторяй шаги, кнопка только последняя. Открытие окна уже встроено. Не обещай изменение настроек. Если цель не покрывается, верни пустой список. Ответ строго JSON: {\"steps\":[1,2]} или {\"steps\":[]}. Никаких других полей, кода или объяснений.";
            var input=JsonSerializer.Serialize(new{goal=req.Goal,dialog=req.Dialog,actions=Options(req.Dialog).Select((s,i)=>new{id=i+1,kind=s.Kind,name=s.Name})});
            using var request=new HttpRequestMessage(HttpMethod.Post,"v1/chat/completions"){Content=JsonContent.Create(new{model,temperature=0,max_tokens=96,stream=false,messages=new[]{new{role="system",content=system},new{role="user",content=input}}})};
            using var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            if(!response.IsSuccessStatusCode)return Results.Json(new{error="Локальная модель не ответила. Проверьте LM Studio и идентификатор модели."},statusCode:503);
            const int max=32768;if(response.Content.Headers.ContentLength>max)return Results.StatusCode(502);
            await using var stream=await response.Content.ReadAsStreamAsync(limit.Token);using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
            while((read=await stream.ReadAsync(chunk.AsMemory(),limit.Token))>0){if(buffer.Length+read>max)return Results.StatusCode(502);buffer.Write(chunk,0,read);}
            using var doc=JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=24});
            var content=doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            var proposal=Parse(content,req.Dialog);
            if(proposal==null)return Results.Json(new{error="Ответ модели не прошёл проверку. Сценарий не изменён."},statusCode:422);
            return Results.Ok(new{steps=proposal});
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return Results.Json(new{error="Истекло время ответа локальной модели."},statusCode:503);}
        catch(Exception e) when(e is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException){return Results.Json(new{error="Локальная модель недоступна или вернула неподдерживаемый ответ."},statusCode:503);}
        finally{Gate.Release();}
    }
    internal static void SelfTest(){
        var opts=Options("sound");var tab=Array.FindIndex(opts,s=>s.Name=="Запись")+1;var button=Array.FindIndex(opts,s=>s.Name=="Свойства")+1;
        string Json(params int[] ids)=>JsonSerializer.Serialize(new{steps=ids});
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Scenario AI proposal contract failed");}
        Assert(Parse(Json(tab,button),"sound")?.Select(s=>s.Name).SequenceEqual(new[]{"Запись","Свойства"})==true);
        Assert(Parse(Json(),"sound")?.Length==0&&Parse(Json(button,tab),"sound")==null&&Parse(Json(tab,tab),"sound")==null&&Parse(Json(0),"sound")==null&&Parse(Json(999),"sound")==null);
        Assert(Parse("{\"steps\":[1],\"command\":\"cmd\"}","sound")==null&&Parse("{\"steps\":[1],\"steps\":[2]}","sound")==null&&Parse("{\"steps\":[\"1\"]}","sound")==null);
        Assert(!Valid(new("browser","Открыть"))&&!Valid(new("sound",new string('x',401)))&&Valid(new("mouse","Открыть вкладку")));
        Console.WriteLine("PASS: local AI scenario proposals, strict action IDs, terminal button, no extra fields");
    }
}
