namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    static partial class DynamicLighting
    {
        internal static void SelfTest()
        {
            const string id = "dev00000000-wdl";
            if (!Target(id, "Динамическое освещение для Windows") ||
                !Target("dev00000abc-wdl", "Windows Dynamic Lighting") ||
                Target("dev00000000-onBoardMemory", "Динамическое освещение для Windows") ||
                Target(id, "Включить режим встроенной памяти") || Target(id, "Game lighting control") ||
                Target("home", "Windows Dynamic Lighting") || Target("dev-wdl", "Windows Dynamic Lighting") ||
                !HasClass("dls-Card DeviceCard MOUSE AnimatedBorder", "MOUSE") || HasClass("DeviceCard MOUSEPAD", "MOUSE"))
                throw new InvalidOperationException("G HUB WDL button identity");

            const uint blue = 0xff9b08, dark = 0x242323;
            var fill = Enumerable.Repeat(blue, 8).ToArray();
            if (Classify(fill) != State.On || Classify(Enumerable.Repeat(dark, 8).ToArray()) != State.Off ||
                Classify([blue, blue, blue, blue, dark, dark, dark, dark]) != State.Unknown ||
                Classify([blue, blue, blue, blue, blue, blue, blue, uint.MaxValue]) != State.Unknown ||
                Classify(Enumerable.Repeat(0x0000ffu, 8).ToArray()) != State.Unknown || Classify(new uint[8]) != State.Unknown)
                throw new InvalidOperationException("G HUB WDL fill classification");

            static void Expect(Check check, State state, Step expected, string key = "")
            {
                if (check.Next(new(state, key)) != expected)
                    throw new InvalidOperationException($"Unexpected G HUB WDL transition for {state}");
            }

            if (!LegacyPage("Общие настройки") || !LegacyPage("General") || LegacyPage("Starting"))
                throw new InvalidOperationException("G HUB legacy page detection");
            var legacy = new Check();
            for (int i = 0; i < 6; i++) Expect(legacy, State.NoCard, Step.Wait);
            Expect(legacy, State.NoCard, Step.Continue);

            var older = new Check();
            Expect(older, State.OtherTab, Step.OpenDevices);
            Expect(older, State.OtherTab, Step.Wait);
            Expect(older, State.Loading, Step.Wait);
            Expect(older, State.Absent, Step.Wait);
            Expect(older, State.Absent, Step.Wait);
            Expect(older, State.Absent, Step.Continue);

            var off = new Check();
            Expect(off, State.Off, Step.Wait, id);
            Expect(off, State.Off, Step.Continue, id);
            if (older.Invoked || off.Invoked) throw new InvalidOperationException("Unwanted G HUB WDL change");

            var active = new Check();
            Expect(active, State.Absent, Step.Wait);
            Expect(active, State.On, Step.Wait, id);
            Expect(active, State.On, Step.TurnOff, id);
            Expect(active, State.On, Step.Wait, id);
            Expect(active, State.Unknown, Step.Wait, id);
            for (int i = 0; i < 4; i++) Expect(active, State.Absent, Step.Wait);
            for (int i = 0; i < 8; i++) Expect(active, State.NoCard, Step.Wait);
            Expect(active, State.On, Step.Wait, id);
            Expect(active, State.On, Step.Wait, id);
            Expect(active, State.Off, Step.Wait, id);
            Expect(active, State.Off, Step.Continue, id);

            var uncertain = new Check();
            for (int i = 0; i < 4; i++) Expect(uncertain, State.Unknown, Step.Wait, id);
            Expect(uncertain, State.On, Step.Stop, "dev00000001-wdl");
            Expect(new Check(), State.Ambiguous, Step.Stop);
            Console.WriteLine("PASS: optional G HUB WDL, isolated mouse selector, one action and same-device readback");
        }
    }
}
