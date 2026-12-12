namespace F5.Shared;

/// <summary>Коды процесса установки. Не передаём по мосту вывод PowerShell, адреса или токены.</summary>
public static class InstallationStatus {
    public const int Heartbeat=20, ManagementAddress=21, SshSetup=22, UpdaterSetup=23,
        StationExists=24, SshEvidence=25, AgentSetup=26, SshAccount=27, SshConflict=28;

    public static string Describe(int code)=>code switch {
        Heartbeat=>"Служба установлена, но свежий heartbeat не получен. Проверьте службу, HTTPS и время станции.",
        ManagementAddress=>"Не подтверждён локальный HTTPS-адрес для SSH. Проверьте DNS, подсеть и сертификат до установки.",
        SshSetup=>"OpenSSH не настроен. Проверьте компоненты Windows, журнал sshd и правила брандмауэра. Повторно не регистрируйте станцию.",
        UpdaterSetup=>"Не подтверждена настройка Updater. Проверьте комплект, ключ выпуска и задачу F5DeviceOpsUpdater в Setup.",
        StationExists=>"Найдена существующая установка. Используйте диагностику или восстановление в Setup.",
        SshEvidence=>"OpenSSH настроен, но нет подтверждения службы и ключа хоста. Проверьте подготовку станции и отпечаток в Local.",
        AgentSetup=>"Не удалось подготовить автозапуск Agent. Проверьте локального пользователя и задачу F5DeviceOpsAgent.",
        SshAccount=>"Нужна включённая локальная учётная запись администратора из политики SSH. Проверьте имя и права.",
        SshConflict=>"Обнаружены существующие настройки OpenSSH или правила порта 22. Они сохранены. Нужна ручная проверка.",
        _=>"Установка не подтверждена (код "+code+"). Проверьте журнал Windows и состояние станции в Setup."
    };
}
