using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>A bounded, foreground-only Windows input lock for an explicit important notice.
/// The same background thread acquires and releases it; the deadline is independent of the UI.</summary>
internal sealed class GuestNoticeInputGuard {
    internal enum State { Pending, Blocked, Unavailable, Released }
    [DllImport("user32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)] static extern bool BlockInput([MarshalAs(UnmanagedType.Bool)]bool block);
    int stopped,state;
    internal State Current=>(State)Volatile.Read(ref state);
    internal void Stop()=>Interlocked.Exchange(ref stopped,1);

    internal static long Deadline(long now,int remainingMs)=>now+Math.Clamp(remainingMs,0,30000);
    /// <summary>Запускает один ограниченный запрос системной блокировки для видимого окна текущего процесса на переднем плане, без повышения прав и повторных попыток.</summary>
    /// <param name="hwnd">Собственный HWND уведомления.</param>
    /// <param name="remainingMs">Остаток срока показа; ограничивается сверху 30 секундами.</param>
    /// <param name="receipt">Отчёт о результате штатного запроса Windows и освобождении.</param>
    /// <returns>Дескриптор ограничителя либо null, когда запрос недопустим.</returns>
    internal static GuestNoticeInputGuard? Start(nint hwnd,int remainingMs,Action<string> receipt){
        if(!OperatingSystem.IsWindows()||remainingMs<=0||!NoticeDesktop.IsOwnForegroundVisible(hwnd))return null;
        var guard=new GuestNoticeInputGuard();
        var end=Deadline(Environment.TickCount64,remainingMs);
        // No elevation, synthetic input, low-level hooks, or retries. If Windows
        // does not allow BlockInput the notice retains ordinary foreground focus.
        bool requested=false,released=false;
        var worker=new Thread(()=>Run(
            ()=>NoticeDesktop.IsOwnForegroundVisible(hwnd),
            enable=>{
                if(enable){requested=true;return BlockInput(true);}
                return released=BlockInput(false);
            },()=>Environment.TickCount64,end,
            ()=>Volatile.Read(ref guard.stopped)!=0,
            Thread.Sleep,s=>{
                Volatile.Write(ref guard.state,(int)s);
                // Reporting must never block the release thread on HTTP or UI work.
                string status=s switch{
                    State.Blocked=>"blocked",
                    State.Released=>released?"released":"release-unknown",
                    _=>requested?"denied":"focus"
                };
                Avalonia.Threading.Dispatcher.UIThread.Post(()=>receipt(status));
            })){
            IsBackground=true,Name="F5 important notice input timeout"
        };
        worker.Start();
        return guard;
    }

    /// <summary>Обеспечивает получение и освобождение ввода на одном потоке; срок, потеря фокуса и отмена прекращают блокировку независимо от UI.</summary>
    /// <param name="foreground">Проверка видимого активного окна.</param>
    /// <param name="change">Операция получения или освобождения блокировки, подставляемая в тестах без реального блокирования ввода.</param>
    /// <param name="now">Монотонное время в миллисекундах.</param>
    /// <param name="end">Абсолютный монотонный предел запроса.</param>
    /// <param name="cancelled">Независимый признак отмены.</param>
    /// <param name="wait">Ограниченная пауза между проверками.</param>
    /// <param name="report">Передача состояния без зависимости от UI.</param>
    internal static void Run(Func<bool> foreground,Func<bool,bool> change,Func<long> now,long end,
        Func<bool> cancelled,Action<int> wait,Action<State> report){
        bool acquired=false;
        try{
            if(cancelled()||now()>=end||!foreground()||!(acquired=change(true))){
                report(State.Unavailable);return;
            }
            report(State.Blocked);
            while(!cancelled()&&foreground()){
                long remaining=end-now();
                if(remaining<=0)break;
                wait((int)Math.Min(remaining,40L));
            }
        }catch(Exception e) when(e is not OutOfMemoryException){
            report(State.Unavailable);
        }finally{
            // The only thread that can release this lock is the acquiring thread.
            // If that thread unexpectedly exits, Windows itself restores input.
            if(acquired){
                try{change(false);}
                catch(Exception e) when(e is not OutOfMemoryException){/* Thread exit releases input. */}
                finally{report(State.Released);}
            }
        }
    }
}
