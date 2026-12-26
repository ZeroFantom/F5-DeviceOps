import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { downloadBlob } from '../../shared/files/download';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useState } from 'react';
import { Download, KeyRound, MonitorCog } from 'lucide-react';
import { BlockReason, Feedback } from '../../shared/ui/AdminUi';
import { writeAdmin, adminTransfer } from '../../shared/api/api';

interface Bootstrap {
  automaticReady: boolean;
  automaticSshReady?: boolean;
  origin: string | null;
  defaults?: {
    agentUser: string;
    autoRefreshSshLogin?: boolean;
    autoLegacyMigration?: boolean;
    releasePublicKey?: string | null;
    ssh: { adminUser: string; publicKey: string; allowPreviewMsi?: boolean; useGitHubPackage?: boolean };
  } | null;
  suggestions?: {
    agentUser?: string;
    adminUser?: string | null;
    releasePublicKey?: string | null;
    sshPublicKey?: string | null;
  } | null;
  sshPublicKey?: string | null;
  sshSetup: { client: string; identity: string; hostTrust: string; reason?: string };
}

const username = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/;
export function BootstrapPanel(props: PageProps & { club: string }) {
  const data = useResource<Bootstrap>('/bootstrap', props, timing.poll.active),
    m = useMutation(props),
    b = data.data,
    setup = b?.sshSetup;
  const [editing, setEditing] = useState(false),
    [agentUser, setAgentUser] = useState(''),
    [sshAdmin, setSshAdmin] = useState(''),
    [releaseKey, setReleaseKey] = useState('');
  const [useGitHubPackage, setUseGitHubPackage] = useState(true);
  const [autoRefreshSshLogin,setAutoRefreshSshLogin]=useState(true);
  const [autoLegacyMigration,setAutoLegacyMigration]=useState(true);
  const publicKey = b?.sshPublicKey || b?.suggestions?.sshPublicKey || '';
  const clientReady = setup?.client === 'ready',
    keyReady = setup?.identity === 'available' && !!publicKey;
  const policy = b?.defaults;
  const keyChanged = !!policy && keyReady && policy.ssh.publicKey.trim() !== publicKey.trim();
  const sshReady = !!policy && !!b?.automaticSshReady && clientReady && keyReady && !keyChanged;
  const sshProblem = !b
    ? null
    : setup?.reason === 'windows-required'
      ? 'Для подготовки SSH нужен F5 Server на Windows.'
      : !clientReady
        ? 'На сервере Windows откройте «Пуск → F5 DeviceOps Server → Подготовить OpenSSH Client». На сервере Ubuntu или Kubuntu установите пакет openssh-client.'
        : setup?.identity === 'review'
          ? 'F5 не может проверить пару ключей. Проверьте права на ключи F5 на сервере.'
          : !keyReady
            ? 'Подготовьте пару ключей SSH на сервере. В политику попадёт только публичный ключ.'
            : keyChanged
              ? 'Ключ сервера изменился. Сверьте его с сохранённым ключом и подтвердите новую пару в политике SSH.'
              : policy && !sshReady
                ? 'Сервер не подтвердил пару ключей для этой политики. Проверьте ключи и настройки SSH.'
                : null;

  const policyReason = m.busy
    ? 'Выполняется запрос.'
    : data.error
      ? 'Не удалось получить актуальные настройки.'
      : !props.club
        ? 'Сначала выберите клуб.'
        : !clientReady || !keyReady
          ? 'Подготовьте клиент и пару ключей SSH на сервере.'
          : !username.test(agentUser.trim())
            ? 'Имя пользователя агента должно содержать от 1 до 20 символов и начинаться с латинской буквы или цифры.'
            : !username.test(sshAdmin.trim())
              ? 'Введите локальное имя администратора Windows. Допустимы латинские буквы, цифры, точка, дефис и подчёркивание.'
              : agentUser.trim().toLowerCase() === sshAdmin.trim().toLowerCase()
                ? 'Обычный пользователь и администратор SSH должны быть разными.'
                : null;

  const registrationReason = data.error
    ? 'Настройки сервера недоступны.'
    : !b || data.loading
      ? 'Получаем настройки…'
      : !props.club
        ? 'Сначала выберите клуб.'
        : !b.origin
          ? 'Ожидается локальный HTTPS сервера.'
          : policy && !sshReady
            ? 'Регистрация приостановлена до подтверждения SSH.'
            : !b.automaticReady
              ? 'Сервер готовит комплект для подключения.'
              : null;
  const blocked =
    registrationReason || (editing ? 'Сохраните изменения политики или отмените редактирование.' : null);
  function edit() {
    setAgentUser(policy?.agentUser || b?.suggestions?.agentUser || 'USER');
    setSshAdmin(policy?.ssh.adminUser || b?.suggestions?.adminUser || '');
    setReleaseKey(policy?.releasePublicKey || b?.suggestions?.releasePublicKey || '');
    setUseGitHubPackage(policy?.ssh.useGitHubPackage !== false);
    setAutoRefreshSshLogin(policy?.autoRefreshSshLogin!==false);
    setAutoLegacyMigration(policy?.autoLegacyMigration!==false);
    setEditing(true);
  }
  async function savePolicy() {
    if (policyReason) {
      m.setError(policyReason);
      return;
    }
    if (
      !(await askConfirm(
        (keyChanged ? 'Заменить сохранённый публичный ключ ключом сервера? ' : '') +
          'Сохранить политику SSH для установки и восстановления на станциях? Она разрешит доступ указанному локальному администратору Windows.' + (autoRefreshSshLogin?' Разрешить также автоматическую проверку входа каждые 5 минут для ранее подтверждённых станций? После неудачи нужен ручной вход.':'') + (autoLegacyMigration?' Разрешить автоматический подписанный переход старых доверенных станций только при свежей проверке загрузки, томов и отсутствии сеансов?':''),
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/bootstrap/defaults', props.session, {
        club: props.club,
        agentUser: agentUser.trim(),
        releasePublicKey: releaseKey.trim() || null,
        ssh: { adminUser: sshAdmin.trim(), publicKey, allowPreviewMsi: false, useGitHubPackage },
        autoRefreshSshLogin,autoLegacyMigration,
      });
      setEditing(false);
      data.refresh();
      m.setNotice('Политика SSH сохранена. Уже зарегистрированные ПК не переустанавливаются.');
    });
  }
  async function download() {
    if (blocked || m.busy) return;
    await m.run(async () => {
      const response = await adminTransfer(
        '/bootstrap/bundle',
        props.session.token,
        { method: 'POST' },
        'Не удалось подготовить Updater',
      );
      downloadBlob('F5-Club-Updater.zip', await response.blob());
      m.setNotice('Комплект готов. Предыдущее приглашение отозвано.');
    });
  }
  const kit = (
    <>
      <div>
        <button
          type="button"
          className={policy ? undefined : 'secondary'}
          disabled={m.busy || !!blocked}
          onClick={() => void download()}
        >
          <Download aria-hidden size={16} /> {policy ? 'Скачать Updater клуба' : 'Скачать без SSH'}
        </button>
      </div>
      <BlockReason reason={blocked} />
      <small>
        До 100 ПК за 24 часа. Новый комплект отзывает предыдущее приглашение. Перезапуск сервера с прежними
        настройками его сохраняет.
      </small>
    </>
  );
  return (
    <section className="panel wizard-panel">
      <div className="section-heading">
        <h2>Первое подключение через Updater</h2>
        <span className={!registrationReason && sshReady ? 'online' : 'muted'}>
          {registrationReason ? 'Подготовка сервера' : sshReady ? 'Готово с SSH' : 'Готово без SSH'}
        </span>
      </div>
      <Feedback error={data.error || m.error} notice={m.notice} />
      <div className="readiness-grid">
        <article>
          <small>Клуб</small>
          <strong>{props.club || 'Не выбран'}</strong>
        </article>
        <article>
          <small>Локальный HTTPS</small>
          <strong className={b?.origin ? 'online' : 'muted'}>{b?.origin ? 'Готов' : 'Ожидание'}</strong>
        </article>
        <article>
          <small>Пара ключей SSH</small>
          <strong className={keyReady ? 'online' : 'muted'}>
            {!b
              ? 'Проверяем…'
              : !clientReady
                ? 'Нужен OpenSSH Client'
                : keyReady
                  ? 'Доступна'
                  : setup?.identity === 'review'
                    ? 'Требует проверки'
                    : 'Подготовка'}
          </strong>
        </article>
        <article>
          <small>Политика SSH</small>
          <strong className={sshReady ? 'online' : 'muted'}>
            {!b
              ? 'Проверяем…'
              : !policy
                ? 'Не задана'
                : sshReady
                  ? 'Подтверждена'
                  : keyChanged
                    ? 'Ключ изменился'
                    : 'Требует проверки'}
          </strong>
        </article>
      </div>
      <div className={editing ? 'settings-stack' : 'settings-columns'}>
        <div className="settings-card settings-form">
          <h3>OpenSSH на станциях Windows</h3>
          {policy ? (
            <p>
              Локальный администратор Windows · <strong>{policy.ssh.adminUser}</strong>
            </p>
          ) : (
            <p>
              Для автоматической установки OpenSSH Server подготовьте пару ключей F5 и сохраните имя
              локального администратора Windows.
            </p>
          )}
          {policy && !editing && (
            <small>
              Источник OpenSSH ·{' '}
              {policy.ssh.useGitHubPackage === false
                ? 'Компонент Windows'
                : 'GitHub · Microsoft 10.4 Preview'}
            </small>
          )}
          {policy&&<small>Автообновление подтверждения входа · {policy.autoRefreshSshLogin!==false?'разрешено':'выключено'}</small>}
          {sshProblem && (
            <p className="feedback" role="status">
              {sshProblem}
            </p>
          )}
          {!editing ? (
            <div className="toolbar">
              {!keyReady && (
                <button
                  type="button"
                  className="secondary"
                  disabled={m.busy || !clientReady || !!data.error}
                  onClick={async () => {
                    if (await askConfirm('Подготовить собственную пару ключей SSH на сервере F5?'))
                      void m.run(async () => {
                        await writeAdmin('/bootstrap/ssh-identity', props.session, { confirm: true });
                        data.refresh();
                      });
                  }}
                >
                  <KeyRound aria-hidden size={16} /> Подготовить ключ SSH
                </button>
              )}
              <button
                type="button"
                className={sshReady ? 'secondary' : undefined}
                disabled={!clientReady || !keyReady || !props.club || m.busy || !!data.error}
                onClick={edit}
              >
                <MonitorCog aria-hidden size={16} />{' '}
                {policy ? 'Изменить политику SSH' : 'Настроить политику SSH'}
              </button>
            </div>
          ) : (
            <form
              className="settings-form"
              onSubmit={(e) => {
                e.preventDefault();
                void savePolicy();
              }}
            >
              <small>
                Обе учётные записи должны существовать на игровых ПК. Используйте разные имена без домена.
              </small>
              <div className="form-grid">
                <label>
                  Обычный пользователь агента
                  <input
                    required
                    value={agentUser}
                    onChange={(e) => setAgentUser(e.target.value)}
                    autoComplete="off"
                    maxLength={20}
                  />
                </label>
                <label>
                  Отдельный администратор SSH
                  <input
                    required
                    value={sshAdmin}
                    onChange={(e) => setSshAdmin(e.target.value)}
                    autoComplete="off"
                    maxLength={20}
                  />
                </label>
              </div>
              <label>
                Источник OpenSSH для игровых ПК
                <select
                  value={useGitHubPackage ? 'github' : 'windows'}
                  onChange={(e) => setUseGitHubPackage(e.target.value === 'github')}
                >
                  <option value="github">GitHub · Microsoft OpenSSH 10.4 Preview (x64)</option>
                  <option value="windows">Компонент Windows</option>
                </select>
              </label>
              <small>
                {useGitHubPackage
                  ? 'F5 проверит подпись и хеш. Если версия на станции старше, служба перезапустится с прежними ключами и настройками. Правила брандмауэра не меняются.'
                  : 'Для новых установок нужен источник компонентов Windows. Windows может добавить правило TCP/22. Установленные версии обслуживает Windows.'}
              </small>
              <label className="checkbox-row">
                <input type="checkbox" checked={autoRefreshSshLogin} onChange={e=>setAutoRefreshSshLogin(e.target.checked)} />
                Автоматически обновлять подтверждение SSH-входа
              </label>
              <small>По умолчанию разрешено; можно явно отключить. Только ранее успешно проверенные станции с действующей привязкой и ключом; не чаще пяти минут на ПК. После ошибки, смены ключа или адреса — ручная проверка. Не запускает установку или ремонт.</small>
              <label className="checkbox-row">
                <input type="checkbox" checked={autoLegacyMigration} onChange={e=>setAutoLegacyMigration(e.target.checked)} />
                Автоматический совместимый переход и подтверждённые повторы
              </label>
              <small>Совместимый SSH-переход только для доверенных зарегистрированных ПК с подписанным комплектом и свежей проверкой. HTTPS повторяется только после подтверждённого отката реальной попытки. При неопределённости не повторяет запись; не переключает защиту и не перерегистрирует ПК.</small>
              {keyChanged && (
                <label>
                  Сохранённый публичный ключ
                  <textarea readOnly rows={2} value={policy?.ssh.publicKey} />
                </label>
              )}
              <label>
                Публичный ключ SSH сервера
                <textarea readOnly rows={2} value={publicKey} />
              </label>
              <details>
                <summary>Ключ подписи обновлений</summary>
                <label>
                  Публичный RSA-ключ (необязательно)
                  <textarea
                    rows={3}
                    value={releaseKey}
                    onChange={(e) => setReleaseKey(e.target.value)}
                    maxLength={4096}
                  />
                </label>
                <small>Пустое поле сохраняет имеющийся ключ. Не вставляйте закрытые ключи.</small>
              </details>
              <BlockReason reason={policyReason} />
              <div className="toolbar">
                <button disabled={!!policyReason}>Сохранить политику</button>
                <button
                  type="button"
                  className="secondary"
                  disabled={m.busy}
                  onClick={() => setEditing(false)}
                >
                  Отмена
                </button>
              </div>
            </form>
          )}
        </div>
        <div className="settings-card settings-form">
          <h3>Установка на ПК</h3>
          {b && !policy && <p>Пока политика не задана, Updater установит Agent и Service без SSH.</p>}
          {sshReady && (
            <p>На игровых ПК Updater подготовит OpenSSH Server, сохранив существующие настройки.</p>
          )}
          {kit}
          <small>
            Распакуйте ZIP целиком. Из обычного сеанса Windows запустите EXE рядом с F5-enrollment.json и
            подтвердите запрос Windows. Закройте игры и завершите задания. Установщик сам остановит Agent и
            службу F5 перед заменой файлов.
          </small>
        </div>
      </div>
      <details>
        <summary>Установка на сервере и журнал ошибок</summary>
        <p>
          На ПК с F5 Server запустите тот же комплект. В «Рабочих станциях» появится метка «Сервер».
          Подключение к самому себе по SSH не требуется.
        </p>
        <p>
          При сбое установщик покажет последние строки журнала. Полный журнал последнего запуска хранится в{' '}
          <code>{String.raw`%ProgramFiles%\F5 DeviceOps Bootstrap\Current\install.log`}</code>.
        </p>
      </details>
    </section>
  );
}
