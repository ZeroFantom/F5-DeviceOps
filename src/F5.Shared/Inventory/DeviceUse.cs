namespace F5.Shared;

// Fixed non-text controls. Only totals for a completed UTC minute go on the wire.
/// <summary>Итоги выборочных наблюдений за кнопками и доступностью микрофона за завершённую минуту UTC.</summary>
public sealed record DeviceUseMinute(long Minute,int Samples,int[] Down,int Mic,DeviceTransitionMinute? Transitions=null);
/// <summary>Определяет фиксированный порядок счётчиков устройств и допустимые границы минутной сводки.</summary>
public static class DeviceUse {
    /// <summary>Идентификаторы кнопок в порядке значений массива Down, без текстового ввода.</summary>
    public static readonly string[] Controls=["mouse-left","mouse-right","mouse-middle","mouse-side1","mouse-side2","key-space","key-shift","key-ctrl","key-esc","key-tab"];
    /// <summary>Проверяет, что минута завершена, данные свежие, а значения счётчиков не превышают число замеров.</summary>
    public static bool Valid(DeviceUseMinute m,long now)=>m.Minute>=now-3&&m.Minute<now&&m.Samples is >=1 and <=12&&
        m.Down?.Length==Controls.Length&&m.Down.All(n=>n>=0&&n<=m.Samples)&&m.Mic is >=-1 and <=1&&DeviceTransitions.Valid(m.Transitions);
}
