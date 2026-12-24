using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Подписанные графы и линейные сценарии: проверка, выбор и выполнение.
    async Task ListSignedGraphs(){
        if(!windowExploration||!CanPlan()){if(history!=null)history.Text+="\n\nГрафы отключены на этом ПК.";return;}
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ графов не настроен.";return;}
        var chat=CaptureChat();
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.FetchGraphs(send,trusted,active.Token);
            if(!SameChat(chat)||!windowExploration||!CanPlan()||trusted!=GuestScenarioClient.ReadTrust())return;
            if(history!=null){
                history.Text+="\n\nF5 · Проверенные графы v2 для этого ПК: "+entries.Length;
                foreach(var e in entries.Take(20))history.Text+="\n• "+e.Graph.Name+" ("+e.Graph.Id+") · "+e.Graph.Nodes.Length+" узлов";
                if(entries.Length>20)history.Text+="\nПоказаны первые 20.";
                history.Text+="\nДля запуска введите «Граф: ID». Открытие окна и каждое действие требуют подтверждения.";
                if(history.Text.Length>8000)history.Text=history.Text[^8000..];
            }
        }catch(OperationCanceledException){}catch{if(SameChat(chat)&&history!=null)history.Text+="\n\nНе удалось подтвердить графовый каталог.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task PrepareSignedGraph(string id){
        if(!windowExploration||!CanPlan())return;
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ графов отсутствует.";return;}
        var chat=CaptureChat();
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.FetchGraphs(send,trusted,active.Token);
            var entry=GuestScenarioClient.MatchGraph(entries,id);
            if(!SameChat(chat)||!windowExploration||!CanPlan()||trusted!=GuestScenarioClient.ReadTrust())return;
            if(entry==null){if(history!=null)history.Text+="\n\nГраф не назначен или отозван.";return;}
            var g=entry.Graph;
            Offer(new(GuestScenarioClient.GraphPlaybackAction,g.Id+":"+entry.Signature,"Открыть разрешённое окно для графа «"+g.Name+"» ("+g.Nodes.Length+" узлов). Каждое нажатие требует отдельного подтверждения"));
        }catch(OperationCanceledException){}catch{if(SameChat(chat)&&history!=null)history.Text+="\n\nНе удалось подтвердить граф.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunSignedGraph(GuestAction action,CancellationToken ct){
        if(!windowExploration||!CanPlan()||AssistantOwner==null||action.Value==null)return new(false,GuestMcp.Denied);
        var chat=CaptureChat();
        var pieces=action.Value.Split(':',2);if(pieces.Length!=2||GuestScenarioClient.ParseGraphId("Граф: "+pieces[0])!=pieces[0])return new(false,GuestMcp.Denied);
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null)return new(false,"Доверенный ключ отсутствует.");
        async Task<SignedGuestScenarioGraphs.Envelope?> Fresh(){
            ct.ThrowIfCancellationRequested();if(trusted!=GuestScenarioClient.ReadTrust())return null;
            var rows=await GuestScenarioClient.FetchGraphs(send,trusted,ct);
            return SameChat(chat)&&trusted==GuestScenarioClient.ReadTrust()?GuestScenarioClient.MatchGraph(rows,pieces[0],pieces[1]):null;
        }
        int completed=0;var window=AssistantOwner!;var oldTop=window.Topmost;
        try{
            var approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Граф недоступен или отозван.");
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Граф недоступен или отозван.");
            var graph=approved.Graph;var expiry=approved.ExpiresAt;
            if(!GuestScenarioGraph.Validate(graph).Valid)return new(false,"Граф не прошёл проверку.");
            explorationRunning=true;window.Topmost=true;
            using var target=GuestWindowExplorer.Start(graph.Dialog);uiTargetPid=target.Id;var pid=uiTargetPid;
            var overall=Stopwatch.StartNew();var observations=new List<GuestScenarioGraph.Observation>();
            bool OnUi()=>!ct.IsCancellationRequested&&SameChat(chat)&&UiHandoffAllowed(pid)&&trusted==GuestScenarioClient.ReadTrust()&&expiry>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            bool Allowed()=>CheckUiOnDispatcher(pid,ct)&&trusted==GuestScenarioClient.ReadTrust()&&expiry>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            GuestActionResult Stop(string reason)=>new(false,reason+" Подтверждено действий: "+completed+". Повторных нажатий не было.");
            if(history!=null)history.Text+="\n\nЕсли системное окно не активно, щёлкните по нему. Граф проверяет только разрешённую навигацию.";
            for(int i=0;i<GuestScenarioGraph.MaxNodes;i++){
                ct.ThrowIfCancellationRequested();
                if(!OnUi()||await Fresh()==null||!OnUi())return Stop("Граф остановлен: окно, политика или назначение недоступны.");
                var route=GuestScenarioGraph.Simulate(graph,observations.ToArray());
                if(route.WaitingFor==null)return new(route.State=="success","Граф завершён: "+(route.State=="success"?"успех":"ошибка")+". Подтверждено действий: "+completed+". Проверьте системное окно.");
                var node=graph.Nodes.Single(n=>n.Id==route.WaitingFor);
                var budget=TimeSpan.FromMilliseconds(node.TimeoutMs??8000);
                var watch=Stopwatch.StartNew();
                bool InspectAllowed()=>watch.Elapsed<budget&&Allowed();
                activityStage="Проверяем узел "+(i+1);SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,graph.Dialog,InspectAllowed,ct,budget-watch.Elapsed),ct);
                watch.Stop();
                if(!OnUi())return Stop("Граф остановлен: потеряно безопасное окно.");
                string? outcome=null;
                var presence=GuestWindowExplorer.GraphPresence(node.Element!,snap);
                if(node.Kind=="condition"){
                    if(watch.Elapsed>=budget||presence==null)return Stop("Условие не удалось подтвердить однозначно.");
                    outcome=presence;
                }else if(watch.Elapsed>=budget){
                    // No invocation has occurred. A pre-action timeout may select the declared edge.
                    outcome="timeout";
                }else if(presence=="false"){
                    outcome="failure";
                }else if(presence!="true"){
                    return Stop("Дерево окна неполное или элемент неоднозначен.");
                }else{
                    var candidate=GuestWindowExplorer.SignedChoice(node.Element!,snap!);
                    if(candidate==null)return Stop("Элемент не найден однозначно.");
                    if(history!=null)history.Text+="\n\nУзел "+node.Id+": "+(candidate.Selected?"Проверить вкладку":"Разрешить действие")+" «"+candidate.Name+"». После подтверждения вернитесь к системному окну.";
                    activityStage="Ожидаем подтверждения";explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    bool consent=false;try{UpdateButtons();consent=await explorationConsent.Task.WaitAsync(AgentDefaults.Timing.ExplorationConsent,ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                    // Refusal and consent timeout are cancellation, never graph edges.
                    if(!consent||!OnUi())return Stop("Граф отменён гостем или истекло подтверждение.");
                    if(await Fresh()==null||!OnUi())return Stop("Назначение или подпись больше не подтверждены.");
                    var authorization=Stopwatch.StartNew();watch.Start();
                    bool Authorized()=>watch.Elapsed<budget&&authorization.Elapsed<TimeSpan.FromSeconds(12)&&Allowed();
                    activityStage="Выполняем узел "+(i+1);SyncActivityNotice();
                    var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap!,candidate,Authorized,ct,budget-watch.Elapsed),ct);
                    watch.Stop();
                    Reply(chat,result.Message);
                    // Invoke can fail after a real click or a blocked UIA provider. Never fall through to another action in that case.
                    if(!result.Ok||watch.Elapsed>=budget||!OnUi())return Stop("Результат действия не подтверждён в пределах бюджета.");
                    completed++;outcome="success";
                }
                observations.Add(new(node.Id,outcome!));
                if(SameChat(chat)&&history!=null)history.Text+="\n\nПереход: "+node.Id+" → "+outcome+".";
            }
            return Stop("Превышено допустимое число узлов.");
        }catch(GuestUiaIsolation.UncertainException e){return new(false,e.Message+" Подтверждено действий: "+completed+".");}
        catch(OperationCanceledException){return new(false,"Граф отменён. Подтверждено действий: "+completed+".");}
        catch{return new(false,"Граф остановлен: окно, связь или подпись не подтверждены. Подтверждено действий: "+completed+". Повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
    async Task ListSignedScenarios(){
        if(!windowExploration||!CanPlan()){if(history!=null)history.Text+="\n\nСценарии отключены или недоступны на этом ПК.";return;}
        var trusted=GuestScenarioClient.ReadTrust();if(trusted==null){if(history!=null)history.Text+="\n\nДоверенный ключ сценариев не настроен. Обратитесь к администратору.";return;}
        var chat=CaptureChat();
        working=true;active=new();UpdateButtons();try{var entries=await GuestScenarioClient.Fetch(send,trusted,active.Token);if(!SameChat(chat)||!windowExploration||!CanPlan()||!string.Equals(trusted,GuestScenarioClient.ReadTrust(),StringComparison.Ordinal))return;if(history!=null){history.Text+="\n\nF5 · Проверенные сценарии для этого ПК: "+entries.Length;foreach(var entry in entries.Take(20)){var s=entry.Scenario;history.Text+="\n• "+s.Name+" ("+s.Id+") · "+string.Join(" → ",s.Steps.Select(x=>x.Name));}if(entries.Length>20)history.Text+="\nПоказаны первые 20 сценариев.";history.Text+="\nГрафы v2: введите «Графы помощи». Для запуска v1 введите «Сценарий: ID» из списка. Открытие окна и каждое нажатие требуют подтверждения.";if(history.Text.Length>8000)history.Text=history.Text[^8000..];}}catch(OperationCanceledException){}catch{if(SameChat(chat)&&history!=null)history.Text+="\n\nНе удалось подтвердить каталог или подписи. Сценарии недоступны.";}finally{working=false;active.Dispose();active=null;UpdateButtons();}}
    async Task PrepareSignedScenario(string id){
        if(!windowExploration||!CanPlan())return;
        var key=GuestScenarioClient.ReadTrust();if(key==null){if(history!=null)history.Text+="\n\nДоверенный ключ отсутствует.";return;}
        var chat=CaptureChat();
        working=true;active=new();UpdateButtons();
        try{
            var entries=await GuestScenarioClient.Fetch(send,key,active.Token);
            var entry=GuestScenarioClient.Match(entries,id);
            if(!SameChat(chat)||!windowExploration||!CanPlan()||key!=GuestScenarioClient.ReadTrust())return;
            if(entry==null){if(history!=null)history.Text+="\n\nСценарий не назначен или отозван.";return;}
            var s=entry.Scenario;
            Offer(new(GuestScenarioClient.PlaybackAction,s.Id+":"+entry.Signature,"Открыть разрешённое окно для сценария «"+s.Name+"». Шаги: "+string.Join(" → ",s.Steps.Select(x=>x.Name))));
        }catch(OperationCanceledException){}catch{if(SameChat(chat)&&history!=null)history.Text+="\n\nНе удалось подтвердить сценарий.";}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunSignedScenario(GuestAction action,CancellationToken ct){
        if(!windowExploration||!CanPlan()||AssistantOwner==null||action.Value==null)return new(false,GuestMcp.Denied);
        var chat=CaptureChat();
        var pieces=action.Value.Split(':',2);if(pieces.Length!=2||GuestScenarioClient.ParseId("Сценарий: "+pieces[0])!=pieces[0])return new(false,GuestMcp.Denied);
        var key=GuestScenarioClient.ReadTrust();if(key==null)return new(false,"Доверенный ключ недоступен.");
        async Task<SignedGuestScenarios.Envelope?> Fresh(){
            ct.ThrowIfCancellationRequested();if(key!=GuestScenarioClient.ReadTrust())return null;
            var rows=await GuestScenarioClient.Fetch(send,key,ct);return SameChat(chat)&&key==GuestScenarioClient.ReadTrust()?GuestScenarioClient.Match(rows,pieces[0],pieces[1]):null;
        }
        int completed=0;var window=AssistantOwner!;var oldTop=window.Topmost;
        try{
            var approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Сценарий недоступен или отозван.");
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            approved=await Fresh();if(approved==null||!windowExploration||!CanPlan())return new(false,"Сценарий недоступен или отозван.");
            var scenario=approved.Scenario;explorationRunning=true;window.Topmost=true;
            using var target=GuestWindowExplorer.Start(scenario.Dialog);uiTargetPid=target.Id;var pid=uiTargetPid;
            var overall=Stopwatch.StartNew();
            bool Allowed()=>CheckUiOnDispatcher(pid,ct)&&key==GuestScenarioClient.ReadTrust()&&scenario.ExpiresAt>DateTimeOffset.UtcNow&&overall.Elapsed<TimeSpan.FromMinutes(3);
            if(history!=null)history.Text+="\n\nЕсли системное окно не активировалось, щёлкните по нему. Сценарий не изменяет настройки автоматически.";
            foreach(var step in scenario.Steps){
                ct.ThrowIfCancellationRequested();
                if(!UiHandoffAllowed(pid)||overall.Elapsed>=TimeSpan.FromMinutes(3))return new(false,"Сценарий остановлен. Шагов подтверждено: "+completed+".");
                activityStage="Проверяем шаг "+(completed+1);SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,scenario.Dialog,Allowed,ct),ct);
                if(!SameChat(chat))return new(false,GuestMcp.Denied);
                var candidate=snap==null?null:GuestWindowExplorer.SignedChoice(step,snap);
                if(candidate==null)return new(false,"Элемент «"+step.Name+"» не найден однозначно. Шагов подтверждено: "+completed+".");
                if(history!=null)history.Text+="\n\nШаг "+(completed+1)+"/"+scenario.Steps.Length+": "+(candidate.Selected?"Проверить уже выбранную вкладку":"Разрешить действие")+" «"+candidate.Name+"». После подтверждения вернитесь к системному окну.";
                activityStage="Ожидаем подтверждения";explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool consent=false;try{UpdateButtons();consent=await explorationConsent.Task.WaitAsync(AgentDefaults.Timing.ExplorationConsent,ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                if(!consent||!UiHandoffAllowed(pid))return new(false,"Сценарий отменён. Шагов подтверждено: "+completed+".");
                var current=await Fresh();if(current==null||!UiHandoffAllowed(pid))return new(false,"Назначение или подпись больше не подтверждены. Шагов: "+completed+".");
                var authorization=Stopwatch.StartNew();
                bool Authorized()=>authorization.Elapsed<TimeSpan.FromSeconds(12)&&Allowed();
                activityStage="Выполняем шаг "+(completed+1);SyncActivityNotice();
                var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap!,candidate,Authorized,ct),ct);
                Reply(chat,result.Message);
                if(!result.Ok)return new(false,"Сценарий остановлен после "+completed+" подтверждённых шагов. "+result.Message);
                completed++;
            }
            return new(true,"Все "+completed+" шага сценария подтверждены. Проверьте итог в системном окне.");
        }catch(GuestUiaIsolation.UncertainException e){return new(false,e.Message+" Подтверждено шагов: "+completed+".");}
        catch(OperationCanceledException){return new(false,"Сценарий отменён. Подтверждено шагов: "+completed+".");}
        catch{return new(false,"Сценарий остановлен: окно, связь или подпись не подтверждены. Шагов: "+completed+". Повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
}
