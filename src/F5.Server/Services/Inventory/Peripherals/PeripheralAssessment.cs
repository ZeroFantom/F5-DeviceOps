using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

/// <summary>Deterministic offline guidance for a redacted diagnostic report; no live access or actions.</summary>
internal static class PeripheralAssessment {
    internal record Category(string Key,string State,string Recommendation);
    internal record Assessment(bool Offline,int Observed,int Attention,int Unknown,string Notice,Category[] Categories);
    static string Guidance(string key)=>key switch{
        "keyboard-input"=>"Повторите одиночные нажатия и удержание выбранных клавиш в локальном тесте; проверьте другое подключение. Не считайте быстрый повтор доказанным дефектом.",
        "mouse-buttons"=>"Повторите одиночные клики каждой нужной кнопки; исключите намеренный двойной клик.",
        "button-hold"=>"Удерживайте выбранную кнопку пять секунд; подтвердите, что не отпускали её намеренно.",
        "wheel-up" or "wheel-down"=>"Прокрутите колесо только в указанную сторону; проверьте обратные события, повторите тест. События не равны делениям колеса.",
        "pointer-movement"=>"Проведите курсор по четырём углам, проверьте коврик и загрязнение сенсора. Это не измерение DPI или polling rate.",
        "audio-left" or "audio-right"=>"Проверьте выбранный выход, Mute, баланс, mono и подключение. Воспроизведите короткий тестовый сигнал на комфортной громкости.",
        _=> "Повторите локальную проверку."
    };
    internal static Assessment Assess(DiagnosticFinding[] findings){
        if(!DiagnosticFindings.Valid(CommandId.DeviceTestLocal,findings))throw new ArgumentException("Invalid findings");
        var byKey=findings.ToDictionary(x=>x.Key,x=>x.State,StringComparer.Ordinal);
        var categories=DiagnosticFindings.Keys(CommandId.DeviceTestLocal).Select(key=>{
            var state=byKey.GetValueOrDefault(key,"unknown");
            return new Category(key,state,state=="ok"?"Наблюдение подтверждено в рамках частичного теста. Это не гарантия исправности.":Guidance(key));
        }).ToArray();
        return new(true,categories.Count(x=>x.State=="ok"),categories.Count(x=>x.State=="attention"),categories.Count(x=>x.State=="unknown"),
            "Разбор предоставленного отчёта, а не диагностика подключённого ПК. Не запускались команды и не считывались устройства. Нужна оценка оператора.",categories);
    }
}
