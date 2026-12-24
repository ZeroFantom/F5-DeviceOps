namespace F5.AgentInternal.Automation;

internal static partial class Program {
    internal static int MsaaSelfTest(){
        try{
            using var host=new MsaaTestWindow();
            var target=new MsaaInstallerWorker.Target(host.Handle,Environment.ProcessId,"F5 MSAA Test");
            var worker=new MsaaInstallerWorker();
            static string? Select(string name)=>name=="Проверить"?"test":null;
            static void Require(bool value,string test){if(!value)throw new InvalidOperationException(test);}
            MsaaInstallerWorker.Outcome Attempt()=>worker.TryStep(target,Select,()=>true,()=>{},out _);
            host.Configure("Проверить","Проверить");
            Require(Attempt()==MsaaInstallerWorker.Outcome.Review,"duplicate");
            host.Configure("Проверить",enabled:false);
            Require(Attempt()!=MsaaInstallerWorker.Outcome.Invoked,"disabled");
            host.Configure("Проверить","ПРИНИМАЮ. ПРОДОЛЖИТЬ");
            Require(Attempt()==MsaaInstallerWorker.Outcome.Consent,"consent");
            host.Configure("Проверить","Перезагрузить");
            Require(Attempt()==MsaaInstallerWorker.Outcome.Review,"unexpected");
            host.Configure("Проверить");
            Require(worker.TryStep(target with{Pid=0},Select,()=>true,()=>{},out _)==MsaaInstallerWorker.Outcome.Review,"owner");
            Require(worker.TryStep(target with{Title="Other"},Select,()=>true,()=>{},out _)==MsaaInstallerWorker.Outcome.Review,"title");
            int checks=0;
            Require(worker.TryStep(target,Select,()=>++checks==1,()=>{},out _)==MsaaInstallerWorker.Outcome.Review,"authority changed");
            Require(worker.TryStep(target,Select,()=>true,()=>host.Configure("Отмена"),out _)==MsaaInstallerWorker.Outcome.Review,"control changed");
            host.Configure("Проверить");
            try{worker.TryStep(target,Select,()=>true,()=>throw new InstallerCancellation.ReviewRequired(),out _);throw new Exception("cancel");}
            catch(InstallerCancellation.ReviewRequired){}
            Require(host.Invocations==0,"unexpected action");
            Require(Attempt()==MsaaInstallerWorker.Outcome.Invoked,"invoke");
            Require(SpinWait.SpinUntil(()=>host.Invocations==1,TimeSpan.FromSeconds(2)),"no WM_COMMAND");
            Require(Attempt()==MsaaInstallerWorker.Outcome.Review&&host.Invocations==1,"duplicate action");
            Console.WriteLine("PASS MSAA: native WM_COMMAND once, duplicate, disabled, consent, unexpected action, PID, title, authority, replaced button, cancellation, no retry");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
