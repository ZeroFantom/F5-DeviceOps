using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

// A Service stop, a failed heartbeat or a timeout is not an administrator's cancellation.
// Own a separate token for the exact ID until its worker returns a durable result.
internal sealed class JobCancellation(Job job) : IDisposable {
    readonly CancellationTokenSource request=new();
    internal CancellationToken Token=>request.Token;

    internal bool Observe(PollResponse poll){
        if(request.IsCancellationRequested||
           !(job.CancelRequested||poll.CancelJobId==job.Id||poll.Job is {CancelRequested:true} update&&update.Id==job.Id))return false;
        request.Cancel();
        return true;
    }

    // Only use this for preparation (HTTP/cache/verification), never an external process.
    // Normalize linked HTTP cancellations to the original token. A timeout alone is a failure.
    internal static async Task<T> Download<T>(TimeSpan timeout,CancellationToken cancel,Func<CancellationToken,Task<T>> load){
        cancel.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try{return await load(limit.Token);}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw new OperationCanceledException(cancel);}
    }

    public void Dispose()=>request.Dispose();

    internal static async Task SelfTest(){
        var job=new Job(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,DateTimeOffset.UtcNow);
        using var current=new JobCancellation(job);
        var other=job with{Id=Guid.NewGuid().ToString("N"),CancelRequested=true};
        if(current.Observe(new(other,CancelJobId:other.Id))||current.Token.IsCancellationRequested)
            throw new Exception("Unrelated job cancelled");
        var waiting=Download(TimeSpan.FromSeconds(5),current.Token,async ct=>{
            await Task.Delay(Timeout.Infinite,ct);return "unexpected";
        });
        if(!current.Observe(new(null,CancelJobId:job.Id))||current.Observe(new(null,CancelJobId:job.Id)))
            throw new Exception("Cancellation not idempotent");
        try{await waiting;throw new Exception("Download not cancelled");}
        catch(OperationCanceledException e) when(e.CancellationToken==current.Token){}
        using var pending=new JobCancellation(other);
        using var repeated=new JobCancellation(job);
        if(!pending.Observe(new(null))||!repeated.Observe(new(job with{CancelRequested=true})))
            throw new Exception("Missing queued or redelivered cancellation");
        try{
            await Download(TimeSpan.Zero,CancellationToken.None,_=>Task.FromCanceled<string>(new CancellationToken(true)));
            throw new Exception("Download timeout lost");
        }catch(OperationCanceledException e) when(e.CancellationToken.IsCancellationRequested){}
    }
}
