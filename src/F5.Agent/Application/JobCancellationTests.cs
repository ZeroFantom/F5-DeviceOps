using F5.AgentInternal.Automation;
using F5.Shared;

namespace F5.AgentInternal;

internal static class JobCancellationTests {
    static void Check(bool condition){
        if(!condition)throw new InvalidOperationException("Agent job cancellation self-test failed");
    }
    internal static void Run(){
        var job=new Job(Guid.NewGuid().ToString("N"),"device-test-local",DateTimeOffset.UtcNow);
        var other=job with {Id=Guid.NewGuid().ToString("N"),CancelRequested=true};
        using var request=new AgentJobControl(job,CancellationToken.None);
        var panel=new TaskCompletionSource<JobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting=panel.Task.WaitAsync(request.Token);
        request.Observe(new(other,CancelJobId:other.Id));
        Check(!request.Requested&&!waiting.IsCompleted);
        request.Observe(new(null,CancelJobId:job.Id));
        request.Observe(new(null,CancelJobId:job.Id));
        Check(request.Requested);
        try{waiting.GetAwaiter().GetResult();throw new InvalidOperationException("Stop request was ignored");}
        catch(OperationCanceledException e) when(e.CancellationToken==request.Token){}
        using var preCancelled=new AgentJobControl(other,CancellationToken.None);
        Check(preCancelled.Requested&&AgentJobControl.Cancelled().State=="cancelled");
        using var replay=new AgentJobControl(job,CancellationToken.None);
        var completed=new JobResult("completed","done");
        panel.SetResult(completed);
        var finished=panel.Task.WaitAsync(replay.Token);
        replay.Observe(new(job with {CancelRequested=true}));
        Check(replay.Requested&&finished.GetAwaiter().GetResult()==completed);
        using var lifetime=new CancellationTokenSource();
        using var background=new AgentJobControl(job,lifetime.Token);
        lifetime.Cancel();
        Check(background.Token.IsCancellationRequested&&!background.Requested);
        Console.WriteLine("PASS: agent job cancellation, matching delivery only, pre-start, wait, replay and shutdown");
        InstallerMarker();
    }

    static void InstallerMarker(){
        var temp=Directory.CreateTempSubdirectory("F5-stop-");
        try{
            var expected=new InstallerRequest(Guid.NewGuid().ToString("N"),"update-ghub",new string('A',64),DateTimeOffset.UtcNow.AddMinutes(2));
            var claim=Path.Combine(temp.FullName,expected.Id+".claimed.json");
            var marker=Path.Combine(temp.FullName,expected.Id+".cancel.json");
            InstallerProtocol.Write(claim,expected);
            InstallerCancellation.BeforeStep(temp.FullName,expected);
            InstallerProtocol.Write(marker,expected with {Sha256=new string('B',64)});
            try{InstallerCancellation.Requested(temp.FullName,expected);throw new InvalidOperationException("Foreign stop marker");}
            catch(InvalidDataException){}
            try{InstallerCancellation.BeforeStep(temp.FullName,expected);throw new InvalidOperationException("Malformed marker allowed UI actions");}
            catch(InstallerCancellation.ReviewRequired){}
            InstallerProtocol.Write(marker,expected);
            Check(InstallerCancellation.Requested(temp.FullName,expected));
            try{InstallerCancellation.BeforeStep(temp.FullName,expected);throw new InvalidOperationException("Installer stop marker was ignored");}
            catch(InstallerCancellation.ReviewRequired){}
            Check(InstallerProtocol.Read<InstallerRequest>(claim)==expected);
            Console.WriteLine("PASS: installer stop signal bound to full request and claim retained after a stop");
        }finally{temp.Delete(true);}
    }
}
