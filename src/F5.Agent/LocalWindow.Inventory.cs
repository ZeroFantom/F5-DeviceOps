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
/// <summary>Отображение инвентаризации ПО, игр и процессов с проверкой PIN-сеанса.</summary>
internal sealed partial class LocalWindow {
    async Task ReadSoftware(){
        RequirePin();var epoch=lockEpoch;
        using var response=await Send(HttpMethod.Post,"admin-pin/software",new AdminPinSession(adminSession!));response.EnsureSuccessStatusCode();
        var data=await response.Content.ReadFromJsonAsync<LocalSoftware>();if(!Unlocked||epoch!=lockEpoch)return;
        if(data?.Sample is not {} sample){software.Text="Служба ещё не отправила инвентаризацию";softwareList.SetItems([]);gameList.SetItems([]);return;}
        var stale=DateTimeOffset.UtcNow-sample.At>TimeSpan.FromHours(1)||sample.At>DateTimeOffset.UtcNow.AddMinutes(5);
        software.Text=$"Инвентаризация: {sample.At.ToLocalTime():dd.MM.yyyy HH:mm}"+(stale?" · данные устарели":"")+(sample.AntiCheats==null?" · отчёт об античитах не получен":" · античиты: только регистрация, не проверка работы");
        softwareList.SetItems(sample.Components.Concat(sample.Launchers??[]).Concat(sample.AdditionalLaunchers??[]).Select(item=>{
            var assessment=data.Assessments?.FirstOrDefault(x=>x.Key==item.Key);var name=SoftwareNames.GetValueOrDefault(item.Key,item.Key);
            var label=stale?"Данные устарели":assessment?.Label??(item.State=="installed"?"Актуальность не подтверждена":item.State=="not-detected"?"Не обнаружено":"Наличие не определено");
            var category=stale?"Устаревшие данные":assessment?.State switch{"update"=>"Требуется обновление","current"=>"Актуальные","newer"=>"Новее каталога","missing"=>"Не обнаружены","stale"=>"Устаревшие данные",_=>item.State=="not-detected"?"Не обнаружены":"Нужна проверка"};
            return new InspectorItem(name,category,label,$"{name} · {item.Version??"версия неизвестна"} · {label}"+(assessment?.Available is {} available?"\nЭталон / каталог: "+available:"")+(item.Activity!=null?" · "+item.Activity:"")+(item.InstallDrive!=null?" · Диск лаунчера: "+(item.InstallDrive=="ambiguous"?"неоднозначно":item.InstallDrive=="unknown"?"не подтверждён":item.InstallDrive):""));
        }).Concat((sample.AntiCheats??[]).Select(item=>{
            var name=AntiCheatCatalog.Name(item.Key);
            var label=stale?"Данные устарели":AntiCheatCatalog.Label(item.State);
            return new InspectorItem(name,"Античиты",label,$"{name} · {label} · работа и совместимость не проверены");
        })));
        gameList.SetItems(sample.Games.Select(x=>new InspectorItem(x.Name,string.IsNullOrWhiteSpace(x.Launcher)?"Без лаунчера":x.Launcher,x.BuildVersion??"Версия неизвестна",$"{x.Name} · {x.Drive??"?"} · {x.Launcher} · ID {x.ProductId??"?"} · сборка {x.BuildVersion??"?"}")));
    }
    async Task ReadProcesses(){RequirePin();var epoch=lockEpoch;var result=await Task.Run(()=>LiveInspection.Read(new ProcessLease("local",null),true));if(Unlocked&&epoch==lockEpoch)RenderProcesses(result.Processes);}
    void RenderProcesses(LiveProcess[] items)=>processesList.SetItems(items);
}
