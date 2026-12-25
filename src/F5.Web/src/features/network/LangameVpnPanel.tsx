import { useState } from 'react';
import { Network } from 'lucide-react';
import { type PageProps, useResource } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { writeAdmin } from '../../shared/api/api';
import { PanelCard } from '../../shared/ui/PanelCard';
import { Feedback } from '../../shared/ui/AdminUi';
import { askConfirm } from '../../shared/ui/ActionDialog';

type Settings = { configured: boolean; canChange: boolean };
export function LangameVpnPanel(props: PageProps) {
  const settings = useResource<Settings>('/langame-vpn', props);
  const mutation = useMutation(props);
  const [token, setToken] = useState('');
  const canChange = settings.data?.canChange === true && !settings.error;
  async function save() {
    if (!canChange || mutation.busy || !/^[A-Za-z0-9._~+/-]+={0,4}$/.test(token) || token.length < 16 || token.length > 512) return;
    if (!(await askConfirm('Сохранить API-токен VPN LANGAME на сервере? Старый ключ будет заменён. Сообщения в LANChat не отправляются.'))) return;
    const value = token;
    setToken('');
    await mutation.run(async () => {
      await writeAdmin<Settings>('/langame-vpn/config', props.session, { token: value, confirm: true });
      settings.refresh();
      mutation.setNotice('Ключ сохранён. Подключение VPN ещё не проверялось.');
    });
  }
  return (
    <PanelCard icon={Network} title="Переключатель VPN LANGAME" description="Настройка серверного канала. Ключ шифруется и никогда не возвращается в браузер.">
      <Feedback error={settings.error || mutation.error} notice={mutation.notice} />
      <p role="status">{settings.loading && !settings.data ? 'Проверка настройки…' : settings.data?.configured ? 'Настроено' : 'Ключ не настроен'}</p>
      {canChange ? (
        <form className="settings-card" onSubmit={e => { e.preventDefault(); void save(); }}>
          <label>
            API-токен LANGAME
            <input type="password" autoComplete="new-password" spellCheck={false} value={token} maxLength={512} minLength={16} required disabled={mutation.busy} onChange={e => setToken(e.target.value)} />
          </label>
          <button type="submit" disabled={mutation.busy || token.length < 16}>Сохранить токен</button>
          <small>Поле намеренно пустое при открытии. Вставьте новый ключ только при первоначальной настройке или замене.</small>
        </form>
      ) : <p>Менять ключ может только старший администратор.</p>}
      <p>В «Действия на ПК → Сеть и подключения» выберите «Переключить VPN (LANGAME)». Каждая отправка меняет текущее состояние на противоположное. Сервер не подтверждает фактическое состояние VPN.</p>
    </PanelCard>
  );
}
