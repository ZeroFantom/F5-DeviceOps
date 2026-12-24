namespace F5.AgentInternal;

// Requests and commits run on the UI thread. Do not cancel the heartbeat
// lifetime until Avalonia accepts the shutdown request.
internal sealed class AgentShutdown(Action<string> log) {
    internal bool Requesting { get; private set; }
    internal bool Stopping { get; private set; }

    internal bool Request(Action shutdown,Action cleanup){
        if(Requesting||Stopping)return true;
        Requesting=true;
        try{
            shutdown();
            // Exit normally commits synchronously. Also cover hosts which only
            // notify listeners after returning from Shutdown.
            Commit(cleanup);
        }catch(Exception e){Failure("desktop",e);}
        finally{Requesting=false;}
        return Stopping;
    }

    internal void Commit(Action cleanup){
        if(Stopping)return;
        Stopping=true;
        Step("cleanup",cleanup);
    }
    internal void Step(string name,Action action){
        try{action();}catch(Exception e){Failure(name,e);}
    }
    internal async Task Observe(string name,Func<Task> action){
        try{await action().ConfigureAwait(false);}
        catch(Exception e){Failure(name,e);}
    }
    internal Task Background(string name,Action action)=>Observe(name,()=>Task.Run(action));
    void Failure(string name,Exception e){
        try{log($"Agent shutdown · {name} · {e.GetType().Name} · 0x{e.HResult:X8}");}
        catch{/* A broken diagnostic sink must not interrupt shutdown. */}
    }
}
