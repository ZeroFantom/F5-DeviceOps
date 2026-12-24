using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using F5.Shared;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using System.Diagnostics;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    // The test window belongs to this process. No desktop enumeration, clicks on
    // external windows, installer, server credentials or administrative session.
    internal static int RecordingSelfTest(){
        using var limit=new Timer(_=>Environment.Exit(124),null,TimeSpan.FromSeconds(25),Timeout.InfiniteTimeSpan);
        var result=1;
        EntryPoint.RunWindow(()=>{
            var button=new Button{Content="F5 test action"};
            Avalonia.Automation.AutomationProperties.SetName(button,"Install");
            Avalonia.Automation.AutomationProperties.SetAutomationId(button,"fixture-button");
            var editor=new TextBox{PasswordChar='*'};
            var window=new Window{Title="G HUB Installer",Width=350,Height=165,
                Content=new StackPanel{Children={button,editor}}};
            window.Opened+=async(_,_)=>{
                try{
                    await Task.Delay(350);
                    var handle=window.TryGetPlatformHandle()?.Handle??throw new InvalidOperationException();
                    await Task.Run(()=>{
                        using var process=Process.GetCurrentProcess();
                        using var automation=new UIA3Automation();
                        var root=automation.FromHandle(handle);
                        if(root.Properties.ProcessId.ValueOrDefault!=process.Id)throw new InvalidOperationException();
                        using var buttons=root.RegisterAutomationEvent(automation.EventLibrary.Invoke.InvokedEvent,TreeScope.Descendants,(_,_)=>{});
                        using var tabs=root.RegisterAutomationEvent(automation.EventLibrary.SelectionItem.ElementSelectedEvent,TreeScope.Descendants,(_,_)=>{});
                        var item=root.FindFirstDescendant(cf=>cf.ByAutomationId("fixture-button"))??throw new InvalidOperationException();
                        var capture=new WindowCapture(CommandId.UpdateGhub,process,handle,new string('B',64));
                        var step=capture.Describe(item,process.Id,"G HUB Installer",false);
                        if(step is not {Name:"Install",AutomationId:"fixture-button",Kind:"button"}||
                           capture.Describe(item,process.Id,"Other window",false)!=null||
                           capture.Describe(item,process.Id,"G HUB Installer",true)!=null||
                           capture.Describe(item,process.Id+1,"G HUB Installer",false)!=null||
                           capture.Describe(root,process.Id,"G HUB Installer",false)!=null)
                            throw new InvalidOperationException("Window recording selector isolation");
                        var field=root.FindFirstDescendant(cf=>cf.ByControlType(ControlType.Edit));
                        if(field!=null&&capture.Describe(field,process.Id,"G HUB Installer",false)!=null)
                            throw new InvalidOperationException("Editable control accepted");
                    });
                    result=0;
                }catch(Exception e){Console.Error.WriteLine("Recording self-test: "+e);}
                finally{window.Close();}
            };
            return window;
        });
        return result;
    }
}
