using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;
internal sealed partial class LocalWindow {
    async Task RunSteamUpdatePilot(){
        RequirePin();
        if(!connected||!desktopAvailable||!IsActive||guest.HasGuestSession||active!=null||serviceJob!=null||localBusy||remoteJobPending||desktopJobPending)
            throw new InvalidOperationException("Пилот требует свободную станцию, активный PIN-сеанс и отсутствие других заданий.");
        var epoch=lockEpoch;var session=adminSession!;
        await Local("Пилот Steam: запрос обновления",async()=>{
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(adminActions.Token,lifetime.Token);
            var ct=cancel.Token;int guards=0;
            bool Ready()=>!ct.IsCancellationRequested&&!exiting&&Unlocked&&connected&&desktopAvailable&&IsActive&&lockEpoch==epoch&&
                adminSession==session&&!guest.HasGuestSession&&active==null&&serviceJob==null&&!remoteJobPending&&!desktopJobPending;
            bool Guard(){
                var attempt=Interlocked.Increment(ref guards);
                if(attempt>2||ct.IsCancellationRequested)return false;
                var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(async()=>{
                    try{
                        if(!Ready()){completion.TrySetResult(false);return;}
                        if(attempt==1){completion.TrySetResult(true);return;}
                        using var response=await Send(HttpMethod.Post,"admin-pin/game-update-pilot",new AdminPinSession(session));
                        completion.TrySetResult(response.StatusCode==System.Net.HttpStatusCode.NoContent&&Ready());
                    }catch{completion.TrySetResult(false);}
                });
                try{return completion.Task.WaitAsync(ct).GetAwaiter().GetResult();}catch{return false;}
            }
            try{
                var result=await GuestUiaIsolation.UpdatePilot(Guard,ct);
                if(Unlocked&&epoch==lockEpoch){
                    detail.Text=result.Ok?"Кнопка обновления вызвана; завершение не подтверждено. Проверьте Steam.":"Вызов не подтверждён. Проверьте Steam вручную; не повторяйте автоматически.";
                    journal.Add(result.Ok?"steam-update-pilot-invoked":"steam-update-pilot-unconfirmed");
                }
            }finally{cancel.Cancel();}
        });
    }
}
