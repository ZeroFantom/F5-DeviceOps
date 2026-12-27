using System.Diagnostics;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Elapsed time starts at the observed phase change, never at an arbitrary timeout.
    readonly Stopwatch stageClock=new();
    string? stageCaption,stageProblem;
    void ObserveStage(string message){
        var caption=message switch{
            "Подготовка локальной поддержки…" or "Проверяем локальную модель…"=>"Проверяем файлы помощника",
            "Устанавливаем LM Studio в фоновом режиме…"=>"Устанавливаем помощника на этот компьютер",
            "Запускаем локальный движок…" or "Перезапускаем локальный движок…"=>"Запускаем помощника",
            "Загружаем базовую модель…"=>"Скачиваем файлы помощника на компьютер",
            var text when text.StartsWith("Загрузка модели")=>"Загружаем помощника в память",
            "Подбираем действие…"=>"Подбираем действие",
            _=>null
        };
        if(stageCaption!=caption){
            stageCaption=caption;
            if(caption==null)stageClock.Reset();else stageClock.Restart();
        }
        if(caption!=null||message.Contains("готова к первому запросу")||message.StartsWith("Готов к вопросам"))
            stageProblem=null;
        else if(message.StartsWith("Не удалось")||message.StartsWith("Нет разрешения")||
                message.StartsWith("Недостаточно")||message.StartsWith("Пакет установки"))
            stageProblem="Не удалось подготовить помощника. Позовите администратора.";
    }

    static string Clock(TimeSpan elapsed)=>$"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
    readonly record struct Step(string Caption,string Detail,int? Percent=null);
    static Step? DescribeStep(string phase,TimeSpan elapsed,long? bytes,long? total){
        string? caption=phase switch{
            "checking"=>"Проверяем файлы помощника",
            "runtime-download"=>"Скачиваем программу для помощника",
            "verifying"=>"Проверяем скачанные файлы",
            "extracting"=>"Распаковываем файлы",
            "bootstrap"=>"Устанавливаем помощника",
            "starting"=>"Запускаем помощника",
            "model-download"=>"Скачиваем файлы для ответов",
            "cache-transfer"=>"Копируем файлы из клуба",
            "extra-model-download"=>"Скачиваем дополнительные файлы",
            "model-check"=>"Проверяем файлы для ответов",
            "loading"=>"Загружаем помощника в память",
            "inference"=>"Готовим ответ",
            _=>null
        };
        if(caption==null||elapsed<TimeSpan.Zero)return null;
        var detail="прошло "+Clock(elapsed);
        if(phase!="runtime-download"||bytes is not long received||total is not long length||
            received<0||length<=0||received>length)return new(caption,detail);
        double fraction=(double)received/length;
        int percent=(int)(100m*received/length);
        // A short sample or a tiny first chunk gives meaningless predictions. The
        // estimate applies only to this file, never to overall inference readiness.
        if(elapsed.TotalSeconds>=5&&fraction is >=.02 and <1){
            var remaining=elapsed.TotalSeconds*(1-fraction)/fraction;
            if(remaining is >=1 and <3600)
                detail="до конца скачивания около "+Clock(TimeSpan.FromSeconds(Math.Ceiling(remaining)));
        }
        return new(caption,$"{percent}%  ·  {detail}",percent);
    }
    Step? ActiveStep(){
        if(!ReportModelProgress||unloading||(!preparing&&!working))return null;
        if(ModelProgress is {} sample&&DescribeStep(sample.Phase,DateTimeOffset.UtcNow-sample.StartedAt,
            sample.BytesReceived,sample.TotalBytes) is {} measured)return measured;
        if(extraPreparing)return new("Скачиваем дополнительные файлы","");
        return new(stageCaption??(preparing?"Готовим помощника":"Готовим ответ"),
            stageClock.IsRunning?"прошло "+Clock(stageClock.Elapsed):"");
    }
    string ChatActivity(bool decision){
        var step=ActiveStep();
        if(progress!=null){
            progress.IsVisible=!decision&&enabled&&(unloading||step!=null||poolEnabled&&working&&!manualPaused);
            progress.IsIndeterminate=step?.Percent==null;
            progress.Value=step?.Percent??0;
        }
        if(!enabled)return "Помощник отключён в клубе";
        if(unloading)return "Освобождаем память для игры…";
        if(decision)return "Проверьте действие и подтвердите или отмените его";
        if(maintenanceActive)return "Идёт обслуживание компьютера";
        if(!AiLeaseAvailable)return "Проверяем доступ к помощнику…";
        if(manualPaused&&preparing)return "Помощник выключен";
        if(step is not {} activeStep)return "";
        return activeStep.Caption+"…"+(activeStep.Detail.Length==0?"":"  ·  "+activeStep.Detail);
    }
}
