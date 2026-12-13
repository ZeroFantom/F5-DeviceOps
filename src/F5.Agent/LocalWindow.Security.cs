using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Animation;
using Avalonia.Media;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Button = Avalonia.Controls.Button;
using TextBox = Avalonia.Controls.TextBox;
using ComboBox = Avalonia.Controls.ComboBox;
using ListBox = Avalonia.Controls.ListBox;
using CheckBox = Avalonia.Controls.CheckBox;
using Control = Avalonia.Controls.Control;
using ProgressBar = Avalonia.Controls.ProgressBar;
using Brush = Avalonia.Media.Brush;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using SystemDecorations = Avalonia.Controls.SystemDecorations;
using Orientation = Avalonia.Layout.Orientation;
using WindowState = Avalonia.Controls.WindowState;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using VerticalAlignment = Avalonia.Layout.VerticalAlignment;

namespace F5.AgentInternal;
/// <summary>PIN-сеанс, разрешения и отзыв локального административного доступа.</summary>
internal sealed partial class LocalWindow {
    bool Unlocked=>desktopAvailable&&adminSession!=null&&DateTimeOffset.UtcNow<adminExpires;
    void RequirePin(){if(!Unlocked){LockAdmin();throw new InvalidOperationException("Требуется PIN администратора.");}}

    async Task RevokePin(string token){try{using var response=await Send(HttpMethod.Post,"admin-pin/logout",new AdminPinSession(token));}catch{/* local lock is already effective; server lease expires independently */}}
    void LockAdmin(bool keepStudioPermit=false){
        // A single, read-only snapshot of a locally selected PID can outlive focus loss.
        var permit=keepStudioPermit&&Unlocked?studioPermit:null;
        studioPermit=null;
        LeavePeripheralTest();peripheralStatus.Text="";peripheralStatus.IsVisible=false;
        var previousSession=adminSession;
        recoveryAutomation?.Cancel();var closingRecovery=recoveryDialog;recoveryDialog=null;closingRecovery?.Close(new JobResult("declined","PIN-сеанс завершён; результат восстановления не подтверждён."));
        rgbRecovery.Lock();rgbRecoveryLabel.Text=rgbRecovery.Persistent?"Watchdog: сохранённое разрешение":"Автовосстановление выключено";rgbWatch=null;lockEpoch++;adminSession=null;adminExpires=default;pinBox.Text="";allowRgb.IsChecked=false;allowClose.IsChecked=false;allowStudio.IsChecked=false;resetMaintenanceConsent?.Invoke();
        usageChart.Record(null);usageLabel.Text="Нет свежих замеров игр и лаунчеров";adminBody.IsVisible=false;adminBody.IsEnabled=false;pinOverlay.IsVisible=true;guest.SetAdministratorMode(false);
        adminActions.Cancel();adminActions.Dispose();adminActions=new();software.Text="Получите снимок программ и игр";softwareList.Clear();gameList.Clear();logs.Clear();logStatus.Text="Журнал ещё не открыт";processesList.Clear();confirmClose.IsChecked=false;transfers?.Locked();
        if(testing){if(testResumeUntil==default)testResumeUntil=DateTimeOffset.UtcNow.AddMinutes(5);}
        else{testResumeUntil=default;foreach(var check in checks)check.SelectedIndex=0;}
        studioPermit=permit;
        if(previousSession!=null)_=RevokePin(previousSession);
        pinHint.Text=pinConfigured?(transferPending?"Есть запрос передачи файла. Введите PIN администратора.":"Введите PIN администратора."):"PIN ещё не настроен либо нет связи. Обратитесь к администратору.";
    }
    async Task Unlock(){
        studioPermit=null;
        if(checkingPin||!desktopAvailable)return;checkingPin=true;var epoch=lockEpoch;var code=pinBox.Text??"";pinBox.Text="";
        try{
            if(cfg==null){pinHint.Text="Станция не зарегистрирована. Требуется техническая настройка.";return;}
            if(code.Length is <6 or >10||!code.All(ch=>ch is >= '0' and <= '9')){pinHint.Text="PIN: от 6 до 10 цифр, без букв и пробелов.";pinBox.Focus();return;}
            using var response=await Send(HttpMethod.Post,"admin-pin/verify",new AdminPinAttempt(code));
            if((epoch!=lockEpoch||!IsVisible)&&!response.IsSuccessStatusCode)return;
            if((int)response.StatusCode==429){pinHint.Text="Слишком много попыток. Повторите через 5 минут.";return;}
            if(!response.IsSuccessStatusCode){pinHint.Text="PIN не принят или не назначен.";return;}
            var grant=await response.Content.ReadFromJsonAsync<AdminPinGrant>();
            if(grant==null||grant.Session.Length!=64||grant.ExpiresAt<=DateTimeOffset.UtcNow){pinHint.Text="Сервер не подтвердил действующий сеанс. Повторите вход.";return;}
            if(epoch!=lockEpoch||!IsVisible){_=RevokePin(grant.Session);return;}
            adminSession=grant.Session;adminExpires=grant.ExpiresAt;pinConfigured=true;
            guest.SetAdministratorMode(true);
            testResumeUntil=default;Navigate(testing?"Периферия":transferPending?"Передача файлов":"Обзор");adminBody.IsEnabled=true;adminBody.IsVisible=true;pinOverlay.IsVisible=false;
            if(transferPending&&!testing&&transfers!=null){try{await transfers.Refresh();}catch{}}
        }catch{pinHint.Text="Нет связи с сервером. Административный доступ закрыт.";}
        finally{checkingPin=false;}
    }
}
