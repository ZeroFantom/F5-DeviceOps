using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    const string ClubSetting = "server-club:v1";
    /// <summary>Состояние привязки сервера к единственному клубу.</summary>
    internal record ClubIdentity(string? Name, string[] ExistingClubs, bool Conflict);
    /// <summary>Сопоставляет выбранный клуб с уже зарегистрированными станциями.</summary>
    internal ClubIdentity ClubState()
    {
        lock (gate)
        {
            var names = records.Select(a => a.Club).Distinct(StringComparer.Ordinal).Order().ToArray();
            using var c = database.Open();
            var saved = EquipmentHistory.Read<ServerClubSetting>(c, null, ClubSetting);
            if (saved == null && names.Length == 1)
            {
                using var t = c.BeginTransaction();
                saved = new(names[0]);
                Database.Put(c, t, "settings", ClubSetting, Database.Json(saved));
                t.Commit();
            }

            return new(saved?.Name, names, names.Length > 1 || (saved != null && names.Any(n => n != saved.Name)));
        }
    }

    /// <summary>Запись имени клуба для таблицы настроек.</summary>
    sealed record ServerClubSetting(string Name);
    /// <summary>Фиксирует имя клуба после проверки конфликтов с существующими станциями.</summary>
    internal ClubIdentity ConfigureClub(string? name)
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 || name.Any(char.IsControl))
                throw new InvalidDataException("Укажите название клуба (1–80 символов).");
            name = name.Trim();
            var state = ClubState();
            if (state.Conflict || state.Name != null && state.Name != name)
                throw new InvalidDataException("Клуб уже закреплён за сервером или есть конфликт старых регистраций. Используйте отдельный сервер для другого клуба.");
            if (state.Name == null)
            {
                using var c = database.Open();
                using var t = c.BeginTransaction();
                Database.Put(c, t, "settings", ClubSetting, Database.Json(new ServerClubSetting(name)));
                t.Commit();
            }

            return ClubState();
        }
    }

    /// <summary>Возвращает единственный разрешённый клуб или отклоняет неоднозначный запрос.</summary>
    internal string RequireClub(string? supplied = null)
    {
        lock (gate)
        {
            var s = ClubState();
            if (s.Conflict || s.Name == null)
                throw new InvalidDataException("Сначала настройте единственный клуб сервера и устраните конфликт старых регистраций.");
            if (!string.IsNullOrWhiteSpace(supplied) && !string.Equals(s.Name, supplied.Trim(), StringComparison.Ordinal))
                throw new InvalidDataException("Этот сервер обслуживает только клуб " + s.Name + ".");
            return s.Name;
        }
    }

    /// <summary>Регистрирует одну станцию в текущем клубе.</summary>
    public object Create(RegisterAgent r)
    {
        lock (gate)
        {
            r = r with
            {
                Club = RequireClub(r.Club)
            };
            var id = Guid.NewGuid().ToString("N");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var serviceToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var created = new AgentRecord(id, r.Name.Trim(), r.Club.Trim(), Secrets.Hash(token), null, null, [],
                Secrets.Hash(serviceToken));
            Save(created);
            records.Add(created);
            return new
            {
                id,
                token,
                serviceToken
            };
        }
    }

    /// <summary>Создаёт набор привязок и возвращает токены только в момент регистрации.</summary>
    public EnrollmentCreated[] CreateBatch(EnrollmentRow[] rows, bool serverHost = false)
    {
        lock (gate)
        {
            // This flag is supplied only by the verified same-host enrollment endpoint, never a request field.
            if (serverHost && (rows.Length != 1 || !ServerName(rows[0].Machine) || !ServerName(rows[0].Name)))
                throw new InvalidDataException("Для локальной установки требуется имя ПК сервера.");
            rows = rows.Select(r => r with { Club = RequireClub(r.Club) }).ToArray();
            var names = new HashSet<(string, string)>();
            foreach (var r in rows)
            {
                var pair = (r.Club.Trim().ToUpperInvariant(), r.Name.Trim().ToUpperInvariant());
                if (!names.Add(pair) || records.Any(a =>
                    string.Equals(a.Name, r.Name.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Club, r.Club.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Повторяющийся ПК: " + r.Club + " / " + r.Name);
            }

            var created = new List<AgentRecord>();
            var results = new List<EnrollmentCreated>();
            foreach (var r in rows)
            {
                var id = Guid.NewGuid().ToString("N");
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var serviceToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                created.Add(new(id, r.Name.Trim(), r.Club.Trim(), Secrets.Hash(token), null, null, [],
                    Secrets.Hash(serviceToken), ServerHost: serverHost));
                results.Add(new(r.Machine, r.Name, r.Club, id, token, serviceToken));
            }

            SaveMany(created);
            records.AddRange(created);
            return results.ToArray();
        }
    }

    /// <summary>Заменяет начальный токен до первого подтверждённого подключения агента.</summary>
    public string? ReissueInitialAgentToken(string id)
    {
        lock (gate)
        {
            var i = records.FindIndex(a => a.Id == id && a.LastSeen == null && a.Snapshot == null);
            if (i < 0)
                return null;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var old = records[i];
            Save(old with { TokenHash = Secrets.Hash(token) });
            return token;
        }
    }

    /// <summary>Снимает станцию с регистрации и синхронизирует журнал восстановления.</summary>
    public bool Remove(string id, Action? removed = null)
    {
        lock (gate)
        {
            if (!records.Any(a => a.Id == id))
                return false;
            var generation = BeginRecovery();
            using (var c = database.Open())
            using (var t = c.BeginTransaction())
            {
                Database.Execute(c, t, "DELETE FROM agents WHERE id=$id", ("$id", id));
                Database.Execute(c, t, "DELETE FROM hardware_latest WHERE id=$id", ("$id", id));
                Database.Execute(c, t, "DELETE FROM hardware_points WHERE id=$id", ("$id", id));
                Database.Execute(c, t, "DELETE FROM software WHERE id=$id", ("$id", id));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", "peripheral-baseline:" + id));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", "component-baseline:" + id));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", EquipmentHistory.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", AutomaticPassport.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", PeripheralConfirmation.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", EquipmentRuntime.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", MaintenanceTrends.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", RestartEvidencePolicy.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", "smartshell-sessions:" + id));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", PeripheralPresenceStore.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", AudioStatusStore.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", PowerControl.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", StationSshTrust.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", AiTuning.Key(id)));
                Database.Execute(c, t, "DELETE FROM settings WHERE id=$id", ("$id", AiPerformance.Key(id)));
                if (generation != null)
                    PutIdentityGeneration(c, t, generation);
                t.Commit();
            }

            records.RemoveAll(a => a.Id == id);
            FinishRecovery(records, generation);
            pinGrants.Remove(id);
            removed?.Invoke();
            return true;
        }
    }
}
