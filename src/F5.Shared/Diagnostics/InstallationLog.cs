using System.ComponentModel;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace F5.Shared;

// Only static, non-sensitive diagnostic messages may be exposed to the installer.
/// <summary>Ошибка установки с заранее подготовленным сообщением, пригодным для показа оператору.</summary>
public sealed class InstallationFailure(string reason):IOException(reason);

/// <summary>Ведёт локальный журнал установки и формирует безопасные сообщения об ошибках.</summary>
public static class InstallationLog {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps Bootstrap","Current");
    static readonly string LogFile=Path.Combine(Root,"install.log");
    static bool enabled;

    /// <summary>Готовит журнал в каталоге установщика, исключая пути с перенаправлением и ограничивая размер прежнего файла.</summary>
    public static void Begin(bool append=false){
        enabled=false;
        if(!OperatingSystem.IsWindows())return;
        try{
            foreach(var dir in new[]{Path.GetDirectoryName(Root)!,Root})
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
            if(File.Exists(LogFile)){
                if((File.GetAttributes(LogFile)&FileAttributes.ReparsePoint)!=0)return;
                if(!append||new FileInfo(LogFile).Length>65536)File.Delete(LogFile);
            }
            enabled=true;
            if(!append)Write("F5 DeviceOps "+ReleaseVersion.Current);
        }catch(Exception){/* Logging must never block recovery. */}
    }
    /// <summary>Добавляет подготовленное сообщение с локальным временем и отключает журнал при ошибке записи.</summary>
    public static void Write(string text){
        if(!enabled)return;
        try{File.AppendAllText(LogFile,$"{DateTime.Now:HH:mm:ss}  {text}{Environment.NewLine}",new UTF8Encoding(true));}
        catch(Exception){enabled=false;}
    }
    /// <summary>Записывает безопасную причину сбоя, выводит её в поток ошибок и возвращает код завершения.</summary>
    public static int Fail(int code,string reason){
        Write($"Код {code}. {reason}");
        Console.Error.WriteLine(reason);return code;
    }
    // Never log raw exceptions, API response bodies, paths, command lines or credentials.
    /// <summary>Подбирает сообщение по типу исключения, исключая необработанные данные системных и сетевых ошибок.</summary>
    internal static string Describe(Exception e)=>e switch{
        InstallationFailure safe=>safe.Message,
        HttpRequestException http when http.StatusCode!=null=>"Ответ сервера HTTP "+(int)http.StatusCode+". Проверьте комплект и доступ к серверу.",
        HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError}=>"Не подтверждён сертификат HTTPS. Проверьте часы ПК и скачайте новый комплект с вашего сервера.",
        HttpRequestException http when http.InnerException is SocketException socket=>Describe(socket),
        HttpRequestException http=>"Не удалось подключиться к F5 Server по HTTPS. "+http.HttpRequestError+".",
        SocketException socket=>"Ошибка сети или DNS. "+socket.SocketErrorCode+". Проверьте сетевой адрес и доступность сервера.",
        InvalidOperationException {InnerException:Win32Exception error}=>Describe(error),
        Win32Exception win=>"Системная операция Windows завершилась ошибкой "+win.NativeErrorCode+".",
        UnauthorizedAccessException=>"Отказано в доступе. Проверьте права администратора и доступ к файлам установки.",
        OperationCanceledException or TimeoutException=>"Превышено время ожидания. Проверьте связь с сервером и состояние служб.",
        JsonException=>"Файл настроек или ответ сервера повреждён. Распакуйте свежий комплект целиком.",
        InvalidDataException=>"Данные не прошли проверку. Проверьте версию и целостность комплекта.",
        IOException io when (io.HResult&65535)==112=>"Недостаточно места на диске.",
        IOException io when (io.HResult&65535) is 32 or 33=>"Файл занят. Закройте запущенные компоненты F5 и повторите установку.",
        _=>$"Ошибка {e.GetType().Name} (0x{e.HResult:X8}). Проверьте указанный этап и журнал Windows."
    };
    /// <summary>Преобразует исключение в сообщение установщика и возвращает указанный код ошибки.</summary>
    public static int Error(Exception e,int code=1)=>Fail(code,Describe(e));
    /// <summary>Проверяет сокрытие исходных сообщений исключений и сохранение диагностического кода HTTP.</summary>
    public static void SelfTest(){
        const string secret="private-test";
        foreach(var error in new Exception[]{new InvalidDataException(secret),new IOException(secret),new JsonException(secret),
            new HttpRequestException(HttpRequestError.SecureConnectionError,secret),new Exception(secret)})
            if(Describe(error).Contains(secret))throw new InvalidOperationException("Installation log exposed raw exception");
        if(!Describe(new HttpRequestException(secret,null,System.Net.HttpStatusCode.Forbidden)).Contains("403"))
            throw new InvalidOperationException("Missing bootstrap error status");
    }
}
