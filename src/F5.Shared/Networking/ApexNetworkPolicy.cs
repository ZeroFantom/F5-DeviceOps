namespace F5.Shared;

// Pure policy used by Windows adapters; never accepts a path or command from a guest or the server.
/// <summary>Сопоставляет проверяемый сетевой компонент с утверждённым отпечатком.</summary>
public static class ApexNetworkPolicy {
    /// <summary>Сравнивает шестнадцатеричные значения с проверкой формата эталона.</summary>
    public static bool Matches(string? approved,string actual)=>approved is {Length:64}&&approved.All(Uri.IsHexDigit)&&string.Equals(approved,actual,StringComparison.OrdinalIgnoreCase);
    /// <summary>Проверяет совпадение, отсутствие и повреждение эталонного значения.</summary>
    public static bool SelfTest()=>Matches(new string('a',64),new string('A',64))&&!Matches(null,new string('A',64))&&!Matches(new string('g',64),new string('g',64))&&!Matches(new string('a',64),new string('b',64));
}
