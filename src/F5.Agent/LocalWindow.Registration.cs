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
        enrollmentButton.IsVisible=cfg==null;
        if(cfg!=null){status.Text="Регистрация сохранена · подключение";pinConnection.Text="● Подключение к серверу";}
        else if(failure!=null){status.Text="Регистрация рабочего стола не завершена";pinConnection.Text="● Проверьте учётную запись Windows и регистрацию агента";}
        else{status.Text="Ожидание регистрации";pinConnection.Text="● Ожидание регистрации рабочего стола";}
    }
    void LoadSettings(){var path=Path.Combine(folder,"settings.json");if(!File.Exists(path))return;cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));if(cfg!=null&&!Valid(cfg))cfg=null;if(cfg!=null){journal.Bind(cfg.Id);rgbRecovery.Bind(folder,cfg.Id);if(rgbRecovery.Persistent)rgbRecoveryLabel.Text="Watchdog: сохранённое разрешение";}}
    static bool Valid(Settings c)=>Uri.TryCreate(c.Server,UriKind.Absolute,out var u)&&(u.Scheme is "https" or "http")&&(u.Scheme=="https"||u.IsLoopback)&&u.AbsolutePath=="/"&&u.UserInfo.Length==0&&u.Query.Length==0&&u.Fragment.Length==0&&Guid.TryParseExact(c.Id,"N",out _)&&c.Token is {Length:64}&&c.Token.All(Uri.IsHexDigit)&&LocalTls.ValidPin(c.TlsPin)&&(c.TlsPin==null||u.Scheme=="https");
    async Task Import(){if(busy||localBusy||active!=null)return;var files=await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions{Title="Регистрация данного ПК",AllowMultiple=false,FileTypeFilter=[new("JSON"){Patterns=["*.json"]}]});if(files.Count!=1)return;await using var stream=await files[0].OpenReadAsync();if(stream.Length>8192)throw new InvalidDataException("Файл слишком большой");using var doc=await JsonDocument.ParseAsync(stream);var e=doc.RootElement;if(e.GetProperty("schema").GetInt32()!=1||e.GetProperty("role").GetString()!="agent"||!string.Equals(e.GetProperty("machine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Регистрация не для данного ПК");var next=new Settings(e.GetProperty("server").GetString()??"",e.GetProperty("id").GetString()??"",e.GetProperty("token").GetString()??"",e.TryGetProperty("tlsPin",out var trust)?trust.GetString():null);if(!Valid(next))throw new InvalidDataException("Некорректная регистрация");if(cfg!=null&&cfg!=next)throw new InvalidOperationException("Станция уже привязана. Для смены привязки используйте технические настройки.");InstallerProtocol.Write(Path.Combine(folder,"settings.json"),next);cfg=next;journal.Bind(next.Id);rgbRecovery.Bind(folder,next.Id);await Tick();}
}
