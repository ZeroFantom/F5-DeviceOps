using System.Diagnostics;

internal static partial class UsbReconnect {
    /// <summary>Сырой снимок остаётся локальным. У составной гарнитуры HID наблюдаем, но не отключаем.</summary>
    sealed record Snapshot(Target[] Targets,Dictionary<string,Node> Rows,Dictionary<string,string> Parents,
        Dictionary<string,string>? Adapters=null){
        internal string[] HidPeers(Target t){
            if(Rows.GetValueOrDefault(t.Parent)?.Service!="USBCCGP")return [];
            return Rows.Values.Where(n=>n.Class=="HIDCLASS"&&n.Service=="HIDUSB"&&
                n.Id!=t.Id&&Parents.GetValueOrDefault(n.Id)==t.Parent)
                .Select(n=>n.Id).Order(StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>Отличает фактический возврат конкретной функции от оставшихся после её исчезновения аудиоточек.</summary>
    sealed record ReturnState(bool Ready,bool Restart,string Text);
    static ReturnState CheckReturn(Target t,Snapshot before,Snapshot now){
        bool Ok(string id)=>now.Rows.GetValueOrDefault(id)?.Ok==true;
        bool Restart(string id)=>now.Rows.GetValueOrDefault(id)?.Restart==true;
        bool Child(string id,string parent)=>Ok(id)&&now.Parents.GetValueOrDefault(id)==parent;
        static string Status(bool ok)=>ok?"в норме":"не подтверждён";
        var parent=Ok(t.Parent)&&now.Rows[t.Parent].Service==before.Rows[t.Parent].Service;
        var function=parent&&Child(t.Id,t.Parent)&&now.Rows[t.Id].Service==t.Driver;
        var exact=now.Targets.Any(n=>n.Ready&&Same(n,t));
        var peers=before.HidPeers(t);
        var hid=peers.Count(id=>Child(id,t.Parent)&&now.Rows[id].Service=="HIDUSB");
        var children=now.Parents.Where(p=>p.Value==t.Id).Select(p=>p.Key).ToArray();
        var restart=Restart(t.Parent)||Restart(t.Id)||peers.Any(Restart)||children.Any(Restart);
        var ready=exact&&function&&hid==peers.Length&&!restart;
        var text=$"Родитель USB · {Status(parent)}. ";
        if(t.Driver is "USBAUDIO" or "USBAUDIO2"){
            int Expected(string role)=>t.Children.Count(id=>AudioRole(id)==role);
            int Active(string role)=>children.Count(id=>AudioRole(id)==role&&Ok(id)&&now.Adapters?.GetValueOrDefault(id)==t.Id);
            var outputs=Active(playback);
            var inputs=Active(recording);
            var expectedOutputs=Expected(playback);
            var expectedInputs=Expected(recording);
            ready&=outputs>0&&outputs==expectedOutputs&&inputs==expectedInputs&&
                expectedOutputs+expectedInputs==t.Children.Length;
            text+=$"Аудиоинтерфейс · {Status(function)}. ";
            if(peers.Length>0)text+=$"HID · {hid} из {peers.Length}. ";
            if(now.Adapters==null)text+="Нет данных о выходе и микрофоне. ";
            else{
                text+=$"Выход · {outputs} из {expectedOutputs}. ";
                text+=expectedInputs>0?$"Вход · {inputs} из {expectedInputs}. ":"Вход до операции не обнаружен. ";
            }
            text+="Слышимость и уровень микрофона проверьте на ПК в разделе «Периферия».";
        }else{
            var input=t.Children.All(id=>Child(id,t.Id));
            ready&=input;
            text+=$"HID · {Status(function)}. Интерфейс ввода · {Status(input)}. Проверьте ввод на ПК.";
        }
        if(!exact)text+=" Исходный состав PnP не подтверждён.";
        return new(ready,restart,text);
    }

    static async Task<ReturnState?> WaitForReturn(string kind,Target t,Snapshot before){
        var waiting=Stopwatch.StartNew();
        var limit=TimeSpan.FromSeconds(kind==Headset?32:12);
        ReturnState? state=null;
        while(waiting.Elapsed<limit){
            await Task.Delay(650);
            try{
                state=CheckReturn(t,before,Discover(kind,readback:true));
                if(state.Ready||state.Restart)break;
            }catch(IOException){state=null;}
        }
        return state;
    }

    /// <summary>Отдельные результаты PnPUtil и повторного чтения. Запрос перезагрузки исключает успех.</summary>
    sealed record CycleResult(int? Remove,int? Scan,ReturnState? State){
        internal bool Restart=>Remove is 3010 or 1641||Scan is 3010 or 1641||State?.Restart==true;
        internal bool Complete=>!Restart&&Remove==0&&Scan==0&&State?.Ready==true;
        internal string Describe(){
            static string Code(int? code)=>code switch{0=>"выполнено",null=>"нет результата",_=>$"код {code}"};
            var text=$"Отключение · {Code(Remove)}. Повторный поиск · {Code(Scan)}. ";
            text+=State?.Text??"Не удалось подтвердить состояние интерфейсов.";
            if(Restart)return text+" Windows запросила перезагрузку. Возврат не подтверждён. Согласуйте перезагрузку с администратором.";
            if(State?.Ready!=true)return text+" Проверьте кабель и подключите устройство вручную. Обновите опись.";
            return Complete?text:text+" Устройство обнаружено, операция PnP не подтверждена.";
        }
    }

    /// <summary>После начала отключения повторный поиск и опрос обязательны даже при ошибке или отмене.</summary>
    static async Task<CycleResult> Cycle(Target t,Func<string[],Task<int>> invoke,Func<Task<ReturnState?>> returned){
        async Task<int?> Run(params string[] args){
            try{return await invoke(args);}
            catch(Exception e) when(e is not OutOfMemoryException){return null;}
        }
        var removed=await Run("/remove-device",t.Id);
        var scan=await Run("/scan-devices","/instanceid",t.Parent);
        ReturnState? state=null;
        try{state=await returned();}
        catch(Exception e) when(e is not OutOfMemoryException){ /* Сохраняем коды PnP и отсутствие подтверждения. */ }
        return new(removed,scan,state);
    }
}
