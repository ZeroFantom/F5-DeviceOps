using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

/// <summary>Итог отдельной проверки с необязательным указанием кнопки, требующей внимания.</summary>
public record DiagnosticFinding(string Key,string State,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? Control=null);
/// <summary>Описывает допустимые результаты проверок периферии, загрузки и системных компонентов Windows.</summary>
public static class DiagnosticFindings {
    /// <summary>Разрешает непустое примечание ограниченной длины только для завершённого локального теста устройств.</summary>
    public static bool ValidNote(string kind,JobResult result)=>result.OperatorNote==null||kind==CommandId.DeviceTestLocal&&result.State=="completed"&&result.OperatorNote is {Length:>0 and <=500} n&&!string.IsNullOrWhiteSpace(n)&&!n.Any(char.IsControl);
    /// <summary>Возвращает набор показателей, которые может сообщить заданная диагностическая команда.</summary>
    public static string[] Keys(string kind)=>kind switch {
        CommandId.DeviceTestLocal=>["keyboard-input","mouse-buttons","button-hold","wheel-up","wheel-down","pointer-movement","audio-left","audio-right"],
        CommandId.FixBootDiagnose=>["boot-bcd","boot-efi","boot-winre"],
        CommandId.FixWindowsDiagnose=>["filesystem","update-services","profile-markers","tpm","secure-boot","vbs","hvci"],
        CommandId.FixWindowsDismCheck or CommandId.FixWindowsDismScan or CommandId.FixWindowsDismRestore=>["component-store"],
        CommandId.FixWindowsSfcVerify or CommandId.FixWindowsSfcRepair=>["system-files"],
        CommandId.FixWindowsChkdskRead=>["chkdsk"],
        _=>[]
    };
    /// <summary>Итоговое сообщение о замечаниях оператора без записи нажатий и звука.</summary>
    public const string PeripheralIssue="Локальный тест периферии: оператор отметил замечания. Требуется проверка. Нажатия и аудио не сохранены.";
    /// <summary>Итоговое сообщение для проверки периферии без замечаний оператора.</summary>
    public const string PeripheralNoIssue="Локальный тест периферии: оператор не отметил замечаний.";
    /// <summary>Проверяет идентификатор клавиши или кнопки мыши по категории теста.</summary>
    public static bool ValidControl(string category,string value)=>category switch{
        "keyboard-input"=>value.Length==1&&value[0] is >= 'A' and <= 'Z'||value is "Space" or "Escape" or "Tab" or "Enter" or "Back" or "LeftShift" or "RightShift" or "LeftCtrl" or "RightCtrl" or "Up" or "Down" or "Left" or "Right"||
            value.Length is 2 or 3&&value[0]=='F'&&int.TryParse(value.AsSpan(1),out var f)&&f is >=1 and <=12&&value=="F"+f,
        "mouse-buttons" or "button-hold"=>value is "mouse-left" or "mouse-right" or "mouse-middle" or "mouse-side1" or "mouse-side2",
        _=>false
    };
    /// <summary>Проверяет уникальность показателей, допустимые состояния и привязку отмеченных кнопок к локальному тесту.</summary>
    public static bool Valid(string kind,DiagnosticFinding[]? data)=>data==null||data.Length<=Keys(kind).Length&&data.All(x=>x!=null&&Keys(kind).Contains(x.Key)&&(x.State is "ok" or "attention" or "unknown")&&(x.Control==null||kind==CommandId.DeviceTestLocal&&x.State=="attention"&&ValidControl(x.Key,x.Control)))&&data.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()==data.Length;
}
