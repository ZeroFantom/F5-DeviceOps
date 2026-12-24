using Avalonia.Controls;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // The local PIN grant is checked by LocalWindow and never becomes a guest grant.
    // Once focus has been handed off, leaving the assistant requires a fresh PIN.
    sealed class AdminChatLease(Func<bool> permitted,bool previousPause,Action<bool> closed) {
        internal bool Valid=>!ended&&permitted();
        internal bool PreviousPause=>previousPause;
        bool handedOff,ended;
        internal bool HandOff(bool workerApproved){
            if(!workerApproved||!Valid)return false;
            handedOff=true;
            return true;
        }
        internal void End(){
            if(ended)return;
            bool mayReturn=!handedOff&&Valid;
            ended=true;
            closed(mayReturn);
        }
    }

    AdminChatLease? adminChat;
    internal Border AdminChatHost {get;}=new(){IsVisible=false,Background=NeonUi.Canvas};
    internal bool AdminChatOpen=>adminChat!=null;
    internal bool AdminChatActive=>adminMode&&GuestLeaseAvailable&&adminChat is {Valid:true}&&
        embeddedAssistant&&expanded&&IsAssistantVisible;
    internal bool AllowAdminHandoff()=>AdminChatActive&&!HasGuestSession&&
        adminChat!.HandOff(AssistantHandoff);

    string AdminGreeting(){
        var status=HasGuestSession
            ?"На ПК есть активный профиль гостя. Доступны только ответы на вопросы."
            :!windowExploration?"Чтобы работать с окнами, разрешите их исследование в настройках ИИ."
            :"Выберите пример в быстрых действиях или опишите, что открыть в приложении или браузере. Перед нажатием я попрошу подтверждение.";
        return "Чем помочь на этом ПК?\n\n"+status+"\n\nНе отправляйте пароли и PIN. При выходе чат очистится.";
    }

    internal bool OpenAdminChat(Func<bool> permitted,Action<bool> closed){
        if(!adminMode||AdminChatOpen||!GuestLeaseAvailable||!permitted())return false;
        accountEpoch++;
        ForgetChat();
        lastUiResult=null;
        lastUiResultAt=default;
        adminChat=new(permitted,manualPaused,closed);
        manualPaused=false;
        try{
            AdminChatHost.Child=BuildAssistantPage(CloseAdminChat);
            AdminChatHost.IsVisible=true;
            UpdateButtons();
            return true;
        }catch{
            CloseAdminChat();
            throw;
        }
    }

    internal void CloseAdminChat(){
        if(adminChat is not {} lease)return;
        adminChat=null;
        accountEpoch++;
        AdminChatHost.IsVisible=false;
        CleanupAssistantPage();
        ForgetChat();
        AdminChatHost.Child=null;
        lastUiResult=null;
        lastUiResultAt=default;
        manualPaused=lease.PreviousPause;
        lease.End();
    }

    internal static void AdminChatSelfTest(){
        StepApprovalSelfTest();
        if(ChatLog.DisplayText("А\n\nБ\r\n\r\nВ")!="А\n \nБ\n \nВ"||ChatLog.DisplayText("")!="")
            throw new InvalidOperationException("Blank chat paragraphs");
        bool permitted=true;
        var returns=new List<bool>();
        var local=new AdminChatLease(()=>permitted,false,returns.Add);
        if(!local.Valid||local.HandOff(false))throw new InvalidOperationException("Unapproved admin handoff");
        local.End();
        local.End();
        var routed=new AdminChatLease(()=>permitted,false,returns.Add);
        if(!routed.HandOff(true)||!routed.Valid)throw new InvalidOperationException("Approved admin handoff");
        routed.End();
        var revoked=new AdminChatLease(()=>permitted,false,returns.Add);
        permitted=false;
        if(revoked.Valid||revoked.HandOff(true))throw new InvalidOperationException("Stale admin handoff");
        revoked.End();
        permitted=true;
        if(revoked.Valid||routed.Valid||local.Valid||!returns.SequenceEqual([true,false,false]))
            throw new InvalidOperationException("Admin chat grant crossed a session boundary");
    }
}
