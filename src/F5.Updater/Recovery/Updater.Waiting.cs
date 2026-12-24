using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;

sealed partial class Updater {
    const string UnverifiedAgentTask="Не подтверждена задача F5DeviceOpsAgent для запущенного Agent. Проверьте задачу в планировщике Windows и способ запуска клиента.";
    static string? RepairWait(int state)=>state switch{
        0=>null,
        4=>"В Windows есть пользовательский сеанс. Для восстановления той же версии нужно завершить сеанс, включая отключённый.",
        _=>"Не удалось проверить сеансы Windows через WTS. Восстановление той же версии отложено."
    };
    static string? BeforeDownloadWait(bool serverBusy){
        if(serverBusy)return "На сервере есть задание F5 в очереди или в работе. Дождитесь его завершения.";
        if(AutomationWait() is {} reason)return reason;
        if(Busy()&&AgentTask()==null)return UnverifiedAgentTask;
        return null;
    }
    static string? InteractiveWait()=>Running("F5.Agent")
        ?"После паузы снова обнаружен процесс F5.Agent. Проверьте открытые окна Agent, Worker и Studio."
        :AutomationWait();
    static string? AutomationWait()=>AutomationWait(Running("F5.Automation"),Path.Combine(Root,"automation"));
    static string? AutomationWait(bool running,string folder){
        if(running)return "Запущен F5.Automation. Дождитесь завершения автоматизации и выхода Worker.";
        if(Directory.Exists(folder))foreach(var file in Directory.EnumerateFiles(folder)){
            if(file.EndsWith(".request.json"))return "Задание автоматизации ожидает приёма Worker. Проверьте очередь FlaUI на станции.";
            if(file.EndsWith(".claimed.json"))return "Worker принял задание. Дождитесь завершения или проверьте незавершённую автоматизацию в Setup Center.";
            if(Path.GetFileName(file)=="studio.claim")return "Установлена блокировка Studio. Завершите запись или проверьте незавершённую автоматизацию в Setup Center.";
        }
        return null;
    }

    // Additional observations are made only after the existing 60-second pause failed.
    // They cannot override that decision. Never send paths, process IDs, user names or command lines.
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern uint WTSGetActiveConsoleSessionId();

    static string AgentTimeout(int count,bool outsideInstallation,bool otherSession,bool game){
        const string timeout="F5.Agent не завершился за 60 с после запроса паузы. ";
        if(outsideInstallation)return timeout+"Обнаружена копия вне каталога установки. Проверьте открытые окна Setup и другие запуски F5.Agent.";
        if(count>1)return timeout+"Запущено несколько экземпляров. Проверьте Worker, Studio и другие сеансы Windows.";
        if(otherSession)return timeout+"Процесс вне активного консольного сеанса. Проверьте вход пользователя на станции.";
        if(game)return timeout+"В том же сеансе обнаружен игровой процесс. Дождитесь завершения игры.";
        if(count==1)return timeout+"Проверьте блокировку рабочего стола, режим администратора, локальные задания и отклик клиента на станции.";
        return timeout+"Уточнить состояние процесса не удалось. Проверьте сеанс и журнал Agent.";
    }
    static string AgentTimeoutDetail(){
        try{
            var agents=Process.GetProcessesByName("F5.Agent");
            try{
                if(agents.Length==0)return AgentTimeout(0,false,false,false);
                var image=Path.Combine(Agent,StationFiles.AgentExecutable);
                foreach(var agent in agents){
                    if(agent.MainModule?.FileName is {} file&&!file.Equals(image,StringComparison.OrdinalIgnoreCase))
                        return AgentTimeout(agents.Length,true,false,false);
                }
                if(agents.Length>1)return AgentTimeout(agents.Length,false,false,false);
                var session=agents[0].SessionId;
                if((uint)session!=WTSGetActiveConsoleSessionId())return AgentTimeout(1,false,true,false);
                var processes=Process.GetProcesses();
                try{
                    return AgentTimeout(1,false,false,processes.Any(p=>p.SessionId==session&&UpdateSessionGuard.IsGame(p.ProcessName)));
                }finally{foreach(var p in processes)p.Dispose();}
            }finally{foreach(var agent in agents)agent.Dispose();}
        }catch(Exception e) when(e is not OutOfMemoryException){return AgentTimeout(0,false,false,false);}
    }
}
