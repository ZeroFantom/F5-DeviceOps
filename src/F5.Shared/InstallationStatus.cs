namespace F5.Shared;

/// <summary>Коды процесса установки. Не передаём по мосту вывод PowerShell, адреса или токены.</summary>
public static class InstallationStatus {
    public const int Heartbeat=20, ManagementAddress=21, SshSetup=22, UpdaterSetup=23,
        StationExists=24, SshEvidence=25, AgentSetup=26, SshAccount=27, SshConflict=28;

    // ManagedSsh.ps1 stage codes are private to the installer. Preserve its public exit codes.
    internal static string SshIssue(int stage)=>stage switch {
        SshAccount=>"account",SshConflict=>"conflict",31=>"capability",32=>"restart",
        33=>"download",34=>"verification",35=>"msi",36=>"service",37=>"config",38=>"firewall",39=>"unlisted",43=>"rollback",44=>"rollback-failed",
        45=>"register",46=>"privileges",47=>"startup",48=>"start",49=>"listener",50=>"exited",51=>"identity",
        _=>"setup"
    };
    public static string? SshIssueText(string? issue)=>issue switch {
        "account"=>Describe(SshAccount),"conflict"=>Describe(SshConflict),
        "capability"=>"Windows не установила OpenSSH Server. Проверьте источник компонентов Windows. В политике SSH доступен пакет GitHub.",
        "unlisted"=>"Windows не показала OpenSSH Server в каталоге, установка через DISM не удалась. В политике SSH доступен пакет GitHub.",
        "restart"=>"Для завершения установки OpenSSH Windows запросила перезагрузку.",
        "download"=>"Не удалось скачать OpenSSH с GitHub. Проверьте доступ станции к github.com и release-assets.githubusercontent.com.",
        "rollback"=>"Новый OpenSSH не прошёл проверку запуска. Служба возвращена к прежней версии.",
        "rollback-failed"=>"Не подтверждён возврат к прежней версии OpenSSH. Проверьте путь службы sshd и её состояние на станции.",
        "verification"=>"Не удалось подтвердить размер, хеш или подпись пакета OpenSSH.",
        "msi"=>"Установка пакета OpenSSH через Windows Installer не завершена.",
        "register"=>"Windows не зарегистрировала службу sshd. Проверьте диспетчер служб.",
        "privileges"=>"Windows не подтвердила список системных привилегий службы sshd.",
        "startup"=>"Windows не подтвердила режим запуска sshd.",
        "start"=>"Служба sshd не запустилась. Проверьте события Service Control Manager в системном журнале Windows.",
        "listener"=>"Служба sshd запущена, но не подтверждён её порт TCP/22. Проверьте, какая программа заняла порт.",
        "exited"=>"Служба sshd завершилась сразу после запуска. Проверьте системный журнал Windows.",
        "identity"=>"Путь к sshd.exe или учётная запись службы не совпадает с параметрами установки F5.",
        "service"=>"Не удалось подтвердить состояние службы sshd после установки.",
        "config"=>"Не удалось подготовить конфигурацию или ключи OpenSSH.",
        "firewall"=>"Прежняя версия F5 не смогла проверить правила SSH. Повторите настройку на обновлённой станции.",
        "evidence"=>Describe(SshEvidence),
        "timeout"=>"Истекло время подготовки OpenSSH.",
        "setup"=>Describe(SshSetup),_=>null
    };

    public static string Describe(int code)=>code switch {
        Heartbeat=>"Служба установлена, но свежий heartbeat не получен. Проверьте службу, HTTPS и время станции.",
        ManagementAddress=>"Не подтверждён локальный HTTPS-адрес для SSH. Проверьте DNS, подсеть и сертификат до установки.",
        SshSetup=>"OpenSSH не настроен. Повторите настройку SSH в обслуживании Agent без повторной регистрации станции.",
        UpdaterSetup=>"Не подтверждена настройка Updater. Проверьте комплект, ключ выпуска и задачу F5DeviceOpsUpdater в Setup.",
        StationExists=>"Найдена существующая установка. Используйте диагностику или восстановление в Setup.",
        SshEvidence=>"OpenSSH настроен, но нет подтверждения службы и ключа хоста. Проверьте подготовку станции и отпечаток в Local.",
        AgentSetup=>"Не удалось подготовить автозапуск Agent. Проверьте локального пользователя и задачу F5DeviceOpsAgent.",
        SshAccount=>"Не удалось подтвердить активную локальную учётную запись администратора из политики SSH. Проверьте имя и права.",
        SshConflict=>"Обнаружены файлы OpenSSH, служба sshd или занятый порт 22. Они сохранены. Нужна ручная проверка.",
        _=>"Установка не подтверждена (код "+code+"). Проверьте журнал Windows и состояние станции в Setup."
    };
}
