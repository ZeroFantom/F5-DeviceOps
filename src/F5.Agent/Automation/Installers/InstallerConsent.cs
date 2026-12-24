namespace F5.AgentInternal.Automation;

// A published selector is neither proof of consent nor permission to accept new terms.
// Check both the saved selector and the live control, including localized accelerator keys.
internal static class InstallerConsent
{
    static readonly string[] Markers = [
        "agree", "accept", "eula", "license", "licence", "terms of use", "terms and conditions",
        "consent", "принима", "принять", "соглас", "лиценз", "условия использован"
    ];
    internal static bool Required(string? label, string? id)
    {
        static bool Match(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var clean = text.Replace("&", "").Replace("_", "");
            return Markers.Any(marker => clean.Contains(marker, StringComparison.OrdinalIgnoreCase));
        }
        return Match(label) || Match(id);
    }
    internal static void SelfTest()
    {
        foreach (var name in new[] { "AGREE AND CONTINUE", "&Accept", "ПРИНИМАЮ. ПРОДОЛЖИТЬ", "Я согласен", "Принять условия" })
            if (!Required(name, null)) throw new InvalidOperationException("Installer consent not detected");
        if (!Required("Next", "button_EulaNext") || Required("Установить", "Install") || Required("NEXT", "NextButton"))
            throw new InvalidOperationException("Installer consent selector mismatch");
    }
}
