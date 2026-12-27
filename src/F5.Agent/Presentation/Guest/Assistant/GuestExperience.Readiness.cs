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
    string? ActiveStep(){
        if(!enabled||unloading||manualPaused||(!preparing&&!working)||poolEnabled&&!AdminChatOpen)return null;
        if(extraPreparing)return "Скачиваем дополнительные файлы";
        return stageCaption??(preparing?"Готовим помощника":"Готовим ответ");
    }
    string ChatActivity(bool decision){
        if(!enabled)return "Помощник отключён в клубе";
        if(unloading)return "Освобождаем память для игры…";
        if(decision)return "Проверьте действие и подтвердите или отмените его";
        if(ActiveStep() is not {} step)return "";
        return step+"…"+(stageClock.IsRunning?"  ·  прошло "+Clock(stageClock.Elapsed):"");
    }
}
