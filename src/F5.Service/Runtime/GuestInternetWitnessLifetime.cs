using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.ServiceProcess;

// Staged lifetime for the isolated Windows test host; F5 production startup still uses stock WindowsServiceLifetime.
/// <summary>Независимая регистрация событий SCM для прототипа доказательства локального сеанса.</summary>
internal sealed class GuestInternetWitnessLifetime:WindowsServiceLifetime
{
    readonly GuestInternetSessionWitness witness;
    /// <summary>Устанавливает SERVICE_ACCEPT_SESSIONCHANGE до запуска зарегистрированного тестового Service.</summary>
    public GuestInternetWitnessLifetime(IHostEnvironment environment,IHostApplicationLifetime applicationLifetime,ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,GuestInternetSessionWitness witness)
        :base(environment,applicationLifetime,loggerFactory,optionsAccessor,windowsServiceOptionsAccessor){
        this.witness=witness;CanHandleSessionChangeEvent=true;
    }
    /// <summary>Передаёт запуск штатному lifetime; отказ старта оставляет наблюдение недоступным.</summary>
    protected override void OnStart(string[] args){
        witness.Stop();
        try{base.OnStart(args);witness.Start();}catch{witness.Stop();throw;}
    }
    /// <summary>Отзывает наблюдение перед штатной остановкой службы.</summary>
    protected override void OnStop(){witness.Stop();base.OnStop();}
    /// <summary>Отзывает наблюдение перед выключением Windows.</summary>
    protected override void OnShutdown(){witness.Stop();base.OnShutdown();}
    /// <summary>Синхронно отзывает подтверждение при любом событии сеанса; никаких внешних вызовов.</summary>
    protected override void OnSessionChange(SessionChangeDescription changeDescription)=>witness.SessionChanged();
    /// <summary>Очистка всегда отзывает текущее подтверждение.</summary>
    protected override void Dispose(bool disposing){if(disposing)witness.Stop();base.Dispose(disposing);}
}
