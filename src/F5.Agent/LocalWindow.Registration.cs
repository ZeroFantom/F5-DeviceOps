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
/// <summary>Регистрация станции и проверка локальных настроек.</summary>
internal sealed partial class LocalWindow {
    DateTimeOffset nextRegistrationCheck;
    string? lastRegistrationFailure;
    void TryLoadRegistration(){
        if(cfg!=null||DateTimeOffset.UtcNow<nextRegistrationCheck)return;
        nextRegistrationCheck=DateTimeOffset.UtcNow.AddSeconds(5);
        // Existing tray instances and manual launches may precede provisioning.
        // Import only the protected grant for the current machine and Windows SID.
        string? failure=null;
        try{ManagedEnrollment.Import(folder);}catch(Exception e){failure=e.GetType().Name;}
        try{LoadSettings();}catch(Exception e){failure=e.GetType().Name;}
        if(failure!=null&&failure!=lastRegistrationFailure)WriteLog("Registration: "+failure);
        lastRegistrationFailure=failure;
        // No user-facing import; managed provisioning and legacy migration are internal.
        if(cfg!=null){status.Text="Регистрация сохранена · подключение";pinConnection.Text="● Подключение к серверу";}
        else if(failure!=null){status.Text="Подключение станции не завершено";pinConnection.Text="● Проверьте службу F5 и учётную запись Windows";}
        else{status.Text="Ожидание автоматического подключения";pinConnection.Text="● Ожидание настройки службы F5";}
    }
    void LoadSettings(){var path=Path.Combine(folder,"settings.json");if(!File.Exists(path))return;cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));if(cfg!=null&&!Valid(cfg))cfg=null;if(cfg!=null){journal.Bind(cfg.Id);rgbRecovery.Bind(folder,cfg.Id);if(rgbRecovery.Persistent)rgbRecoveryLabel.Text="Watchdog: сохранённое разрешение";}}
    static bool Valid(Settings c)=>Uri.TryCreate(c.Server,UriKind.Absolute,out var u)&&(u.Scheme is "https" or "http")&&(u.Scheme=="https"||u.IsLoopback)&&u.AbsolutePath=="/"&&u.UserInfo.Length==0&&u.Query.Length==0&&u.Fragment.Length==0&&Guid.TryParseExact(c.Id,"N",out _)&&c.Token is {Length:64}&&c.Token.All(Uri.IsHexDigit)&&LocalTls.ValidPin(c.TlsPin)&&(c.TlsPin==null||u.Scheme=="https");
    /// <summary>Синхронизирует адрес прямых загрузок с Service, не меняя закреплённый сертификат или токен.</summary>
    void ApplyRecoveredOrigin(Settings current,string? origin){
        if(cfg!=current||LocalTransport.RecoveredOrigin(current.Server,current.TlsPin,origin) is not {} next)return;
        var updated=current with{Server=next.GetLeftPart(UriPartial.Authority)};
        if(!Valid(updated))return;
        try{
            var path=Path.Combine(folder,"settings.json");
            if(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!=current)return;
            InstallerProtocol.Write(path,updated);cfg=updated;
            WriteLog("Server address synchronized with service");
        }catch(Exception e){WriteLog("Server address synchronization: "+e.GetType().Name);}
    }
}
