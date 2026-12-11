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
        async Task Issue(){
            if(gate.Ready)return;
            var code=await endpoints.IssueLocalCode(ct);
            // This is the interactive operator's console, not an application log sink.
            Console.WriteLine();
            Console.WriteLine("F5 Server — обязательная первичная настройка");
            Console.WriteLine("Откройте на этом компьютере: "+url);
            Console.WriteLine("Одноразовый код (10 минут): "+code);
            Console.WriteLine("Для нового кода нажмите I в этом окне. Старый код и сеанс будут отозваны.");
        }
        await Issue();
        while(!gate.Ready&&!ct.IsCancellationRequested){
            try{
                if(Console.KeyAvailable){
                    var key=Console.ReadKey(intercept:true);
                    if(key.Key==ConsoleKey.I)await Issue();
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
