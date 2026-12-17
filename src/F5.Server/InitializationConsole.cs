/// <summary>Локальная выдача одноразового кода в интерактивном окне F5 Server.
/// Не пишет код в ILogger, HTTP, файл или перенаправленный stdout.
/// Не содержит механизма обхода при отсутствии интерактивной консоли.</summary>
internal static class InitializationConsole{
    internal static async Task Run(InitializationGate gate,InitializationEndpoints endpoints,Uri localOrigin,CancellationToken ct){
        if(gate.Ready)return;
        if(!localOrigin.IsLoopback||localOrigin.Scheme is not ("http" or "https")||
           localOrigin.UserInfo.Length!=0||localOrigin.AbsolutePath!="/"||localOrigin.Query.Length!=0||localOrigin.Fragment.Length!=0)
            throw new InvalidDataException("Invalid local initialization listener");
        if(!Environment.UserInteractive||Console.IsInputRedirected||Console.IsOutputRedirected){
            Console.Error.WriteLine("Первый запуск требует интерактивного локального окна F5 Server.");
            return;
        }
        var url=new Uri(localOrigin,"/setup").AbsoluteUri;
        string code="";
        async Task Issue(){
            if(gate.Ready)return;
            code=await endpoints.IssueLocalCode(ct);
            // This is the interactive operator's console, not an application log sink.
            Console.WriteLine();
            Console.WriteLine("F5 Server — обязательная первичная настройка");
            Console.WriteLine("Откройте на этом компьютере: "+url);
            Console.WriteLine("Одноразовый код (10 минут): "+code);
            Console.WriteLine("Нажмите C, чтобы скопировать код. Вставьте его в мастер с помощью Ctrl+V.");
            Console.WriteLine("Для нового кода нажмите I в этом окне. Старый код и сеанс будут отозваны.");
        }
        await Issue();
        while(!gate.Ready&&!ct.IsCancellationRequested){
            try{
                if(Console.KeyAvailable){
                    var key=Console.ReadKey(intercept:true);
                    if(key.Key==ConsoleKey.I||key.KeyChar is 'ш' or 'Ш')await Issue();
                    else if(key.Key==ConsoleKey.C||key.KeyChar is 'с' or 'С'){
                        if(!endpoints.CanCopy(code)){
                            code="";
                            Console.WriteLine("Код уже использован или истёк. Для новой настройки нажмите I.");
                        }else if(await InitializationClipboard.Copy(code,ct))
                            Console.WriteLine("Код скопирован. Вставьте его в мастер и очистите историю буфера обмена.");
                        else Console.WriteLine(OperatingSystem.IsWindows()
                            ?"Выделите только код в консоли и нажмите Ctrl+C."
                            :"Выделите только код в терминале и нажмите Ctrl+Shift+C.");
                    }
                }
            }catch(InvalidOperationException){
                Console.Error.WriteLine("Интерактивная консоль недоступна. Запустите F5 Server локально.");
                return;
            }
            await Task.Delay(250,ct);
        }
        if(gate.Ready)Console.WriteLine("Первичная настройка завершена. Доступен обычный вход.");
    }
}
