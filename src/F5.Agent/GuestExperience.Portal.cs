using Avalonia.Controls;

namespace F5.AgentInternal;

/// <summary>One guest surface, hosted below the main window controls and outside the admin body.</summary>
internal sealed partial class GuestExperience {
    internal Grid GuestHost {get;}=new(){IsVisible=false,Background=GuestPortalUi.Background};
    internal Action? RevealGuest {get;set;}
    internal Action? GuestViewChanged {get;set;}
    internal Action? GuestPolicyApplied {get;set;}
    GuestClubPage? clubPage;
    void OpenClub(bool faceit=false){
        if(!LanAvailable)return;
        CloseTools();
        var epoch=accountEpoch;
        clubPage=new GuestClubPage(send,()=>epoch==accountEpoch&&LanAvailable,ReturnToGuest,faceit);
        GuestHost.Children.Add(clubPage);UpdateGuestHost();
    }
    void CloseClub(){
        if(clubPage==null)return;
        GuestHost.Children.Remove(clubPage);clubPage.Dispose();clubPage=null;
    }
    Control? assistantPage;
    Control? VisibleAssistant=>AdminChatOpen?AdminChatHost.Child:assistantPage;
    bool IsAssistantVisible=>VisibleAssistant?.IsEffectivelyVisible==true;
    bool IsAssistantActive=>IsAssistantVisible&&VisibleAssistant!.IsEffectivelyEnabled&&TopLevel.GetTopLevel(VisibleAssistant) is Window{IsActive:true};
    internal bool IsAccountPage=>accountPage?.IsVisible==true;
    enum Destination { Profile, Rooms, GameHub, Assistant }
    Destination afterLogin;
    string? requestedInvite;
    bool requestedLaunch;

    // Pages under a tool are hidden and untabbable. Keep lobby choices when returning from a profile.
    void UpdateGuestHost(){
        Control? page=(Control?)clubPage??assistantPage??(Control?)gameHub??accountPage??lanWindow;
        foreach(var child in GuestHost.Children)child.IsVisible=child.IsEnabled=ReferenceEquals(child,page);
        GuestHost.IsVisible=page!=null;
        GuestViewChanged?.Invoke();
    }

    void CloseAssistant(){
        if(assistantPage is not {} page)return;
        CleanupAssistantPage();
        assistantPage=null;GuestHost.Children.Remove(page);
    }
    void CloseTools(){CloseClub();CloseAssistant();CloseGameHub();}
    void ReturnToGuest(){
        CloseTools();
        if(lanWindow==null&&accountPage==null&&GuestEntryAvailable)ShowAccount(Destination.Profile);
        else UpdateGuestHost();
    }
    internal void CloseGuestPages(){
        CloseAdminChat();accountEpoch++;CloseTools();ForgetChat();CloseAccount();CloseLanPage();UpdateGuestHost();
    }
    void OpenAssistant(){
        if(!GuestEntryAvailable)return;
        RevealGuest?.Invoke();
        if(!GuestSignedIn){ShowAccount(Destination.Assistant);return;}
        if(assistantPage!=null)return;
        CloseClub();CloseGameHub();
        assistantPage=BuildAssistantPage(ReturnToGuest);
        GuestHost.Children.Add(assistantPage);UpdateGuestHost();
    }
    internal void OpenProfile(bool reveal=true){
        if(!GuestEntryAvailable)return;
        if(reveal)RevealGuest?.Invoke();
        ShowAccount(Destination.Profile);
    }
}
