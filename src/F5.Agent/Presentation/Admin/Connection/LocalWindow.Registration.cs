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
    string? lastRegistrationFailure,registrationFieldError;
    void TryLoadRegistration(){
        if(cfg!=null||DateTimeOffset.UtcNow<nextRegistrationCheck)return;
        nextRegistrationCheck=DateTimeOffset.UtcNow.AddSeconds(5);
        // Existing tray instances and manual launches may precede provisioning.
        // Import only the protected grant for the current machine and Windows SID.
        string? failure=null;
        try{ManagedEnrollment.Import(folder);}catch(Exception e){failure=e.GetType().Name;}
        registrationFieldError=null;try{LoadSettings();}catch(Exception e){failure=e.GetType().Name;}
        if(failure!=null&&failure!=lastRegistrationFailure)WriteLog("Registration: "+failure);
        lastRegistrationFailure=failure;
        // No user-facing import; managed provisioning and legacy migration are internal.
        if(cfg!=null){status.Text="Регистрация сохранена · подключение";pinConnection.Text="● Подключение к серверу";}
        else if(failure!=null){status.Text="Подключение станции не завершено";pinConnection.Text=registrationFieldError??"● Проверьте службу F5 и учётную запись Windows";}
        else{status.Text="Ожидание автоматического подключения";pinConnection.Text="● Ожидание настройки службы F5";}
    }
    void LoadSettings(){var path=Path.Combine(folder,AgentDefaults.Files.Settings);if(!File.Exists(path))return;cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));if(cfg!=null&&RegistrationError(cfg) is {} reason){cfg=null;registrationFieldError=reason;throw new InvalidDataException(reason);}if(cfg!=null){journal.Bind(cfg.Id);rgbRecovery.Bind(folder,cfg.Id);if(rgbRecovery.Persistent)rgbRecoveryLabel.Text="Watchdog: сохранённое разрешение";}}
    static string? RegistrationError(Settings c){
        if(!Uri.TryCreate(c.Server,UriKind.Absolute,out var u)||u.Scheme is not ("https" or "http")||u.Scheme!="https"&&!u.IsLoopback||u.AbsolutePath!="/"||u.UserInfo.Length!=0||u.Query.Length!=0||u.Fragment.Length!=0)return "Адрес Server: требуется HTTPS без пути и реквизитов (HTTP только loopback).";
        if(!Guid.TryParseExact(c.Id,"N",out _))return "ID станции: некорректный GUID.";
        if(c.Token is not {Length:64}||!c.Token.All(Uri.IsHexDigit))return "Токен Agent: некорректный формат.";
        if(!LocalTls.ValidPin(c.TlsPin)||c.TlsPin!=null&&u.Scheme!="https")return "TLS: некорректный отпечаток или протокол.";
        return null;
    }
    static bool Valid(Settings c)=>RegistrationError(c)==null;
    /// <summary>Синхронизирует адрес прямых загрузок с Service, не меняя закреплённый сертификат или токен.</summary>
    void ApplyRecoveredOrigin(Settings current,string? origin){
        if(cfg!=current||LocalTransport.RecoveredOrigin(current.Server,current.TlsPin,origin) is not {} next)return;
        var updated=current with{Server=next.GetLeftPart(UriPartial.Authority)};
        if(!Valid(updated))return;
        try{
            var path=Path.Combine(folder,AgentDefaults.Files.Settings);
            if(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!=current)return;
            InstallerProtocol.Write(path,updated);cfg=updated;
            WriteLog("Server address synchronized with service");
        }catch(Exception e){WriteLog("Server address synchronization: "+e.GetType().Name);}
    }
}
