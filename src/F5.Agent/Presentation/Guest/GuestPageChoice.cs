using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace F5.AgentInternal;

/// <summary>Отмечает текущий раздел линией и текстом для программ чтения с экрана. Размер кнопки при выборе не меняется.</summary>
internal static class GuestPageChoice {
    internal static void Mark(Button button,bool selected,string description){
        button.BorderThickness=new(0,0,0,2);
        button.BorderBrush=selected?GuestPortalUi.Accent:Brushes.Transparent;
        AutomationProperties.SetHelpText(button,selected?"Выбрано. "+description:description);
    }
}
