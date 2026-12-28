using F5.Shared;
using System.Text;

namespace F5.AgentInternal;

internal static partial class ViceLinkMenu
{
    internal static void SelfTest()
    {
        static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Vice Link menu policy failed.");
        }
        static void Reject(Action run)
        {
            try { run(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unsafe Vice Link menu input accepted.");
        }

        Check(Select(null, false) == null && Select("ru", false) == null && Select("keep", true) == null);
        Check(Select(null, true) == "ru" && Select("ru", true) == "ru");
        Check(Select("ar", false) == "ar" && Select("en", true) == "en");
        Reject(() => Select("en\nport=1", true));
        Check(Edit("", "ru") == "[mp]\r\nlanguage=ru\r\n");
        Check(Edit("[mp]\n[other]\nlanguage=en", "ar") == "[mp]\nlanguage=ar\n[other]\nlanguage=en");
        Check(Edit("language=en\n[mp]\nlanguage=", "ar") == "language=en\n[mp]\nlanguage=ar");
        Check(Edit("[local]\nname=abc", "en") == "[local]\nname=abc\n[mp]\nlanguage=en\n");
        Reject(() => Edit("[mp]\nLanguage=ru\nlanguage=ar", "en"));
        Reject(() => Edit("[mp]\n[MP]", "ru"));
        Reject(() => Edit("[mp]\nlanguage=ar\0", "ru"));

        var fixture = "\uFEFF[Mp] ; options\r\nnickname=Игрок\r\n; language=en\n\tLanguage = en  # menu\r\n[ui]\nlanguage=en";
        var before = Encoding.UTF8.GetBytes(fixture);
        var after = Encoding.UTF8.GetBytes(fixture.Replace(" = en ", " = ar "));
        var previousReport = Last;
        var folder = Directory.CreateTempSubdirectory("f5-menu-");
        try
        {
            var file = Path.Combine(folder.FullName, "mp.ini");
            File.WriteAllBytes(file, before);
            int guards = 0;
            try { Publish(file, "ar", () => ++guards == 1); throw new InvalidOperationException("Busy client ignored."); }
            catch (OperationCanceledException) { }
            Check(File.ReadAllBytes(file).SequenceEqual(before));
            guards = 0;
            try
            {
                Publish(file, "ar", () =>
                {
                    if (++guards == 2) File.AppendAllText(file, "\nport=42");
                    return true;
                });
                throw new InvalidOperationException("Concurrent menu edit overwritten.");
            }
            catch (IOException) { }
            Check(File.ReadAllText(file).EndsWith("\nport=42", StringComparison.Ordinal));
            File.WriteAllBytes(file, before);
            Publish(file, "ar", () => true);
            Check(File.ReadAllBytes(file).SequenceEqual(after));
            guards = 0;
            Publish(file, "ar", () => ++guards == 1);
            Check(guards == 1 && folder.GetFiles().Length == 1);
            File.Delete(file);
            void Write(string language) => Publish(file, language, () => true);
            ApplySelection("en", false, Write);
            Check(File.ReadAllText(file) == "[mp]\r\nlanguage=en\r\n");
            Check(Last is { Version: ViceLinkEdition.StandardVersion, Status: "written", Language: "en" });
            ApplySelection("ru", false, Write);
            Check(Last is { Version: ViceLinkEdition.StandardVersion, Status: "unsupported", Language: null });
            Check(File.ReadAllText(file) == "[mp]\r\nlanguage=en\r\n");

            ApplySelection("ru", true, Write);
            var report = Last ?? throw new InvalidOperationException("Missing Vice Link report.");
            Check(report is { Version: ViceLinkEdition.LocalizedVersion, Status: "written", Language: "ru" });
            Check(File.ReadAllText(file) == "[mp]\r\nlanguage=ru\r\n");
            ApplySelection("keep", true, Write);
            Check(ReferenceEquals(Last, report));

            File.WriteAllText(file, "[mp]\nlanguage=en\nlanguage=ar");
            Reject(() => ApplySelection("ru", true, Write));
            Check(Last is { Status: "error", Language: null });
            var now = DateTimeOffset.UtcNow;
            bool Valid(ViceLinkMenuReport? item) => ViceLinkMenuReport.Valid(item, now);
            Check(Valid(null) && Valid(report) && Valid(Last));
            Check(!Valid(report with { Version = ViceLinkEdition.StandardVersion }) &&
                !Valid(report with { Status = "error" }) && !Valid(report with { Status = "unknown" }) &&
                !Valid(report with { Language = "untrusted" }) && !Valid(report with { At = now.AddHours(1) }));
        }
        finally
        {
            Volatile.Write(ref last, previousReport);
            folder.Delete(true);
        }
    }
}
