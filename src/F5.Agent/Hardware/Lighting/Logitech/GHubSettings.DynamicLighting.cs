using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace F5.AgentInternal;

internal static partial class GHubSettings
{
    /// <summary>Checks the mouse card before the global lighting switch. Each attempt can issue only one WDL action.</summary>
    static partial class DynamicLighting
    {
        const string HomeId = "home";
        static readonly string[] Devices = ["Устройства", "Devices"];
        static readonly string[] Labels = [
            "Динамическое освещение для Windows", "Динамическая подсветка для Windows",
            "Динамическое освещение Windows", "Динамическая подсветка Windows",
            "Windows Dynamic Lighting", "Dynamic Lighting for Windows"
        ];

        enum State { Loading, OtherTab, NoCard, Absent, Unknown, On, Off, Ambiguous }
        enum Step { Wait, OpenDevices, TurnOff, Continue, Stop }
        readonly record struct Observation(State State, string Id = "");

        // A missing control is optional only before the first sighting. A disappearing
        // or replaced device after Invoke is never evidence that lighting turned off.
        sealed class Check
        {
            string? observed;
            bool opened;
            Observation previous;
            int samples;
            internal bool Invoked { get; private set; }

            internal Step Next(Observation current)
            {
                if (current.State == State.Ambiguous) return Step.Stop;
                if (current.Id.Length > 0)
                {
                    observed ??= current.Id;
                    if (observed != current.Id) return Step.Stop;
                }
                samples = previous == current ? samples + 1 : 1;
                previous = current;
                if (current.State == State.OtherTab && !opened && observed == null)
                {
                    opened = true;
                    return Step.OpenDevices;
                }
                // An older UI can lack card metadata. Give a newly opened Devices tab time to populate.
                if (observed == null && (current.State == State.Absent && samples >= 3 ||
                    current.State == State.NoCard && samples >= 7)) return Step.Continue;
                if (current.State == State.Off && samples >= 2) return Step.Continue;
                if (current.State == State.On && !Invoked && samples >= 2)
                {
                    Invoked = true;
                    return Step.TurnOff;
                }
                return Step.Wait;
            }
        }

        static bool HasClass(string? classes, string name) =>
            classes?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.OrdinalIgnoreCase) == true;

        static bool DeviceId(string id) =>
            id.Length is >= 8 and <= 48 && id.StartsWith("dev", StringComparison.OrdinalIgnoreCase) &&
            id.EndsWith("-wdl", StringComparison.OrdinalIgnoreCase) &&
            id.AsSpan(3, id.Length - 7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

        static bool Home(AutomationElement e) => e.ControlType is ControlType.ListItem or ControlType.TabItem or ControlType.Button &&
            Same(e.Properties.AutomationId.ValueOrDefault, HomeId) && Named(e.Properties.Name.ValueOrDefault, Devices);

        static bool? MouseCard(AutomationElement button, int pid)
        {
            var parent = button.Parent;
            for (int i = 0; i < 10 && parent != null; i++, parent = parent.Parent)
            {
                if (parent.Properties.ProcessId.ValueOrDefault != pid || parent.ControlType is ControlType.Document or ControlType.Window)
                    break;
                var css = parent.Properties.ClassName.ValueOrDefault;
                if (!HasClass(css, "DeviceCard")) continue;
                if (HasClass(css, "MOUSE")) return true;
                if (HasClass(css, "KEYBOARD") || HasClass(css, "HEADSET") || HasClass(css, "MOUSEPAD")) return false;
                return null;
            }
            return null;
        }

        static bool Target(string id, string? name) => DeviceId(id) && OptionLabel(name, Labels);

        static State Read(AutomationElement button, int pid, IntPtr hwnd, string id)
        {
            if (!Available(button, pid) || button.ControlType is not (ControlType.Button or ControlType.CheckBox) ||
                button.Properties.AutomationId.ValueOrDefault != id || !Target(id, button.Properties.Name.ValueOrDefault) ||
                MouseCard(button, pid) != true) return State.Unknown;
            if (button.Patterns.Toggle.IsSupported)
                return button.Patterns.Toggle.Pattern.ToggleState.Value switch
                {
                    ToggleState.On => State.On,
                    ToggleState.Off => State.Off,
                    _ => State.Unknown
                };
            // Chromium exposes dev…-wdl as Invoke-only in some versions.
            return button.Patterns.Invoke.IsSupported ? ReadFill(hwnd, button.BoundingRectangle) : State.Unknown;
        }

        static bool LegacyPage(string? label) => Named(label, Settings) || Named(label, Gear) ||
            Named(label, GeneralTitles) || Named(label, General) || OptionLabel(label, Lighting);

        static Observation Observe(AutomationElement[] page, int pid, IntPtr hwnd, out AutomationElement? target)
        {
            target = null;
            if (page.Length == 0) return new(State.Loading);
            var homes = page.Where(e => Home(e) && Offscreen(e) == false).Take(2).ToArray();
            if (homes.Length > 1) return new(State.Ambiguous);
            var home = homes.SingleOrDefault();
            bool cards = false;
            foreach (var e in page)
            {
                if (HasClass(e.Properties.ClassName.ValueOrDefault, "DeviceCard") && Offscreen(e) == false)
                    cards = true;
                var id = e.Properties.AutomationId.ValueOrDefault ?? "";
                if (!id.EndsWith("-wdl", StringComparison.OrdinalIgnoreCase) &&
                    (e.ControlType is not (ControlType.Button or ControlType.CheckBox) || !OptionLabel(e.Properties.Name.ValueOrDefault, Labels)))
                    continue;
                var mouse = MouseCard(e, pid);
                if (mouse == false) continue;
                if (mouse == null || !Target(id, e.Properties.Name.ValueOrDefault) || target != null)
                    return new(State.Ambiguous);
                target = e;
            }
            if (target != null)
            {
                var id = target.Properties.AutomationId.ValueOrDefault ?? "";
                return new(Read(target, pid, hwnd, id), id);
            }
            if (home == null)
            {
                // Older clients have no device navigation item or WDL control.
                if (cards) return new(State.Absent);
                return page.Any(e => Offscreen(e) == false && LegacyPage(e.Properties.Name.ValueOrDefault))
                    ? new(State.NoCard) : new(State.Loading);
            }
            if (HasClass(home.Properties.ClassName.ValueOrDefault, "active") ||
                home.Patterns.SelectionItem.IsSupported && home.Patterns.SelectionItem.Pattern.IsSelected.Value)
                return new(cards ? State.Absent : State.NoCard);
            target = home;
            return new(State.OtherTab);
        }

        /// <summary>Read a new tree after navigation and every action. Never retry an uncertain Invoke.</summary>
        internal static bool Prepare(Func<AutomationElement[]> refresh, int pid, IntPtr hwnd, Action guard, CancellationToken ct,
            out bool changed)
        {
            changed = false;
            var check = new Check();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(30))
            {
                guard();
                var current = Observe(refresh(), pid, hwnd, out var target);
                switch (check.Next(current))
                {
                    case Step.Stop: return false;
                    case Step.Continue: return true;
                    case Step.OpenDevices:
                        guard();
                        if (target == null || !Home(target) || !Available(target, pid) || target.Patterns.Toggle.IsSupported)
                            return false;
                        if (target.Patterns.SelectionItem.IsSupported) target.Patterns.SelectionItem.Pattern.Select();
                        else if (target.Patterns.Invoke.IsSupported) target.Patterns.Invoke.Pattern.Invoke();
                        else return false;
                        break;
                    case Step.TurnOff:
                        guard();
                        if (target == null || Read(target, pid, hwnd, current.Id) != State.On) return false;
                        guard();
                        changed = true;
                        if (target.Patterns.Toggle.IsSupported) target.Patterns.Toggle.Pattern.Toggle();
                        else target.Patterns.Invoke.Pattern.Invoke();
                        break;
                }
                if (ct.WaitHandle.WaitOne(400)) ct.ThrowIfCancellationRequested();
            }
            return false;
        }
    }
}
