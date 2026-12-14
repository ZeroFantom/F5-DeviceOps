using FlaUI.Core.AutomationElements;
using FlaUI.Core.Exceptions;

namespace F5.AgentInternal.Automation;

/// <summary>Translates unsupported UI Automation operations without forwarding window text from the child.</summary>
internal static class UiaSupport
{
    internal const string Code = "uia-unsupported";
    internal const string Detail = "FlaUI запущен, но окно не поддерживает запрошенное действие или свойство UI Automation. Проверьте окно и сценарий вручную. Автоматического повтора не было.";

    internal static bool Unsupported(Exception? error)
    {
        for (var depth = 0; error != null && depth < 8; depth++, error = error.InnerException)
            if (error is UnsupportedOperation or NotImplementedException or MethodNotSupportedException or PatternNotSupportedException or PropertyNotSupportedException ||
                error.HResult == unchecked((int)0x80004001)) return true;
        return false;
    }

    // Only the ID is optional in recorded selectors. Required IDs still have to match exactly.
    internal static string OptionalId(AutomationElement button)
    {
        try { return button.Properties.AutomationId.ValueOrDefault ?? ""; }
        catch (Exception e) when (Unsupported(e)) { return ""; }
    }

    internal sealed class UnsupportedOperation() : Exception(Detail);
}
