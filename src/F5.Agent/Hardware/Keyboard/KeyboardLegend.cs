using Avalonia.Input;

namespace F5.AgentInternal;

// Key has duplicate enum values (e.g. Oem4/OemOpenBrackets). A locale-dependent
// character or Enum.ToString() is not a stable identity for a physical key.
internal static class KeyboardLegend {
    internal const string Prefix="Клавиша ";
    internal static string? Id(PhysicalKey physical,Key logical){
        if(physical is >=PhysicalKey.A and <=PhysicalKey.Z or >=PhysicalKey.NumPad0 and <=PhysicalKey.NumPad9)
            return physical.ToString();
        if(physical is >=PhysicalKey.Digit0 and <=PhysicalKey.Digit9)return "D"+physical.ToString()[^1];
        return physical switch{
            PhysicalKey.Backquote=>"OemTilde",PhysicalKey.Backslash=>"OemPipe",PhysicalKey.IntlBackslash=>"OemBackslash",
            PhysicalKey.BracketLeft=>"OemOpenBrackets",PhysicalKey.BracketRight=>"OemCloseBrackets",
            PhysicalKey.Comma=>"OemComma",PhysicalKey.Period=>"OemPeriod",PhysicalKey.Equal=>"OemPlus",
            PhysicalKey.Minus=>"OemMinus",PhysicalKey.Quote=>"OemQuotes",PhysicalKey.Semicolon=>"OemSemicolon",
            PhysicalKey.Slash=>"OemQuestion",PhysicalKey.CapsLock=>"CapsLock",PhysicalKey.Backspace=>"Back",
            PhysicalKey.Enter=>"Enter",PhysicalKey.NumPadEnter=>"NumPadEnter",PhysicalKey.NumPadAdd=>"Add",
            PhysicalKey.NumPadClear=>"NumPad5",PhysicalKey.NumPadDivide=>"Divide",PhysicalKey.NumPadSubtract=>"Subtract",
            PhysicalKey.NumPadMultiply=>"Multiply",PhysicalKey.NumPadDecimal or PhysicalKey.NumPadComma=>"Decimal",
            PhysicalKey.MetaLeft=>"LWin",PhysicalKey.MetaRight=>"RWin",PhysicalKey.ScrollLock=>"Scroll",
            PhysicalKey.PrintScreen=>"PrintScreen",PhysicalKey.AltLeft=>"LeftAlt",PhysicalKey.AltRight=>"RightAlt",
            PhysicalKey.ShiftLeft=>"LeftShift",PhysicalKey.ShiftRight=>"RightShift",
            PhysicalKey.ControlLeft=>"LeftCtrl",PhysicalKey.ControlRight=>"RightCtrl",
            _=>logical switch{
                Key.OemOpenBrackets=>"OemOpenBrackets",Key.OemCloseBrackets=>"OemCloseBrackets",
                Key.OemTilde=>"OemTilde",Key.OemPipe=>"OemPipe",Key.OemBackslash=>"OemBackslash",
                Key.OemQuotes=>"OemQuotes",Key.OemSemicolon=>"OemSemicolon",Key.OemQuestion=>"OemQuestion",
                Key.PageUp=>"PageUp",Key.PageDown=>"PageDown",Key.Enter=>"Enter",Key.CapsLock=>"CapsLock",
                Key.PrintScreen=>"PrintScreen",Key.None=>null,_=>logical.ToString()
            }
        };
    }

    internal static string Caption(string name){
        if(!name.StartsWith(Prefix,StringComparison.Ordinal))return name;
        string key=name[Prefix.Length..];
        return Prefix+(key switch{
            "OemTilde"=>"~ / Ё","OemOpenBrackets"=>"[ / Х","OemCloseBrackets"=>"] / Ъ",
            "OemBackslash"=>"< / >","OemPipe"=>"\\ / |","OemMinus"=>"−","OemPlus"=>"= / +",
            "OemQuotes"=>"' / Э","OemSemicolon"=>"; / Ж","OemComma"=>", / Б","OemPeriod"=>". / Ю","OemQuestion"=>"/ / ?",
            "LWin"=>"Win слева","RWin"=>"Win справа","LeftCtrl"=>"Ctrl слева","RightCtrl"=>"Ctrl справа",
            "LeftAlt"=>"Alt слева","RightAlt"=>"Alt справа","LeftShift"=>"Shift слева","RightShift"=>"Shift справа",
            "Back"=>"Backspace","Space"=>"Пробел","Scroll"=>"Scroll Lock","NumPadEnter"=>"Num Enter",
            "Multiply"=>"Num ×","Divide"=>"Num ÷","Add"=>"Num +","Subtract"=>"Num −","Decimal"=>"Num .",
            ['D',>= '0' and <= '9']=>key[1..],_ when key.StartsWith("NumPad",StringComparison.Ordinal)=>"Num "+key[6..],
            _ when key.StartsWith("Oem",StringComparison.Ordinal)=>"дополнительная",_=>key
        });
    }
    internal static void SelfTest(){
        if(Id(PhysicalKey.None,Key.Oem4)!="OemOpenBrackets"||Id(PhysicalKey.None,Key.Oem3)!="OemTilde"||
           Id(PhysicalKey.None,Key.Oem6)!="OemCloseBrackets"||Id(PhysicalKey.None,Key.Return)!="Enter"||
           Id(PhysicalKey.NumPadEnter,Key.Enter)!="NumPadEnter"||Id(PhysicalKey.NumPad1,Key.End)!="NumPad1"||
           Id(PhysicalKey.Digit0,Key.D0)!="D0"||Id(PhysicalKey.BracketLeft,Key.None)!="OemOpenBrackets"||
           Id(PhysicalKey.MetaLeft,Key.None)!="LWin"||Id(PhysicalKey.None,Key.None)!=null||
           Caption(Prefix+"OemTilde")!=Prefix+"~ / Ё"||Caption("Мышь: левая")!="Мышь: левая")
            throw new Exception("Keyboard alias or physical key mismatch");
    }
}
