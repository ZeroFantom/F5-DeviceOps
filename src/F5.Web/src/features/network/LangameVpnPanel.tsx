import { useRef, useState } from 'react';
import { Network } from 'lucide-react';
import { type PageProps, useResource } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { writeAdmin } from '../../shared/api/api';
import { adminTransfer } from '../../shared/api/http';
import { PanelCard } from '../../shared/ui/PanelCard';
import { Feedback } from '../../shared/ui/AdminUi';
import { askConfirm } from '../../shared/ui/ActionDialog';

type Settings = { configured: boolean; canChange: boolean; targets: string[]; guestTargets: string[]; imported: boolean; mediaField: string | null };
type Preview = { sha256: string; targets: string[]; guestTargets: string[]; mediaField: string; matched: number; registered: number };
const maxImportBytes = 256 * 1024;
export function LangameVpnPanel(props: PageProps) {
  const settings = useResource<Settings>('/langame-vpn', props);
  const mutation = useMutation(props);
  const [token, setToken] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<Preview | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const canChange = settings.data?.canChange === true && !settings.error;
  const validFile = file != null && file.size > 0 && file.size <= maxImportBytes && /\.exe$/i.test(file.name);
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
  async function inspect() {
    if (!canChange || mutation.busy || !validFile || !file) return;
    const chosen = file;
    setPreview(null);
    await mutation.run(async () => {
      const response = await adminTransfer('/langame-vpn/import?confirm=false', props.session.token, {
        method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: chosen,
      });
      const result = await response.json() as Preview;
      if (!/^[a-fA-F0-9]{64}$/.test(result.sha256) || !Array.isArray(result.targets) || !result.targets.length ||
        !Array.isArray(result.guestTargets) || !Number.isInteger(result.matched) || !Number.isInteger(result.registered))
        throw new Error('Сервер вернул неполный результат проверки файла.');
      setPreview(result);
      mutation.setNotice('Файл проверен. Текущая конфигурация не изменена.');
    });
  }
  async function apply() {
    if (!canChange || mutation.busy || !validFile || !file || !preview || (preview.registered > 0 && preview.matched === 0)) return;
    const chosen = file, checked = preview;
    if (!(await askConfirm('Применить переключатель «' + chosen.name + '»? Будут заменены токен и список из ' + checked.targets.length +
      ' ПК. Проверьте, что файл выдан именно вашему клубу. Сообщения в LANChat не отправляются.'))) return;
    await mutation.run(async () => {
      await adminTransfer('/langame-vpn/import?' + new URLSearchParams({ confirm: 'true', sha256: checked.sha256 }), props.session.token, {
        method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: chosen,
      });
      settings.refresh();
      setToken('');setFile(null);setPreview(null);
      if (fileInput.current) fileInput.current.value = '';
      mutation.setNotice('Переключатель сохранён. Проверьте работу на одном свободном ПК.');
    });
  }
  return (
    <PanelCard icon={Network} title="Переключатель VPN LANGAME" description="Настройка серверного канала. Импортируются только проверенные параметры; ключ шифруется и никогда не возвращается в браузер.">
      <Feedback error={settings.error || mutation.error} notice={mutation.notice} />
      <p role="status">{settings.loading && !settings.data ? 'Проверка настройки…' : settings.data?.configured ? 'Настроено' : 'Ключ не настроен'}</p>
      {settings.data?.configured && (
        <div className="settings-card">
          <strong>{settings.data.imported ? 'Импортированный переключатель' : 'Ручная настройка'}</strong>
          <p>Разрешённые имена ПК: {settings.data.targets?.length || 0}. Для гостей: {settings.data.guestTargets?.length || 0}.</p>
          <small>{settings.data.targets?.join(', ')}</small>
        </div>
      )}
      {canChange ? (
        <>
          <div className="settings-card">
            <h3>Импорт или замена переключателя EXE</h3>
            <label>
              Файл переключателя VPN (.exe)
              <input ref={fileInput} type="file" accept=".exe,application/octet-stream" disabled={mutation.busy} onChange={e => { setFile(e.target.files?.[0] || null); setPreview(null); }} />
            </label>
            <button type="button" disabled={mutation.busy || !validFile} onClick={() => void inspect()}>Проверить EXE</button>
            {file && !validFile && <p role="alert">Выберите EXE размером до 256 КБ.</p>}
            {preview && (
              <div aria-label="Предпросмотр переключателя">
                <strong>Найдено {preview.targets.length} имён ПК</strong>
                <p>Совпадений с зарегистрированными: {preview.matched} из {preview.registered}. Для гостей: {preview.guestTargets.length}.</p>
                <small>{preview.targets.join(', ')}</small>
                <p>Формат поля: {preview.mediaField}. Токен найден, но не отображается.</p>
                {preview.registered > 0 && preview.matched === 0 && <p role="alert">Нет совпадающих станций. Проверьте принадлежность файла клубу.</p>}
                <button type="button" disabled={mutation.busy || (preview.registered > 0 && preview.matched === 0)} onClick={() => void apply()}>Применить переключатель</button>
              </div>
            )}
            <small>Файл анализируется на Server без запуска. Проверка не сохраняет EXE и не отправляет запросов LANChat.</small>
          </div>
          <form className="settings-card" onSubmit={e => { e.preventDefault(); void save(); }}>
            <h3>Ручная настройка токена</h3>
            <label>
              API-токен LANGAME
              <input type="password" autoComplete="new-password" spellCheck={false} value={token} maxLength={512} minLength={16} required disabled={mutation.busy} onChange={e => setToken(e.target.value)} />
            </label>
            <button type="submit" disabled={mutation.busy || token.length < 16}>Сохранить токен</button>
            <small>Поле намеренно пустое при открытии. Замена токена сохраняет текущий список ПК.</small>
          </form>
        </>
      ) : <p>Менять переключатель и ключ может только старший администратор.</p>}
      <p>В «Действия на ПК → Сеть и подключения» выберите «Переключить VPN (LANGAME)». Каждая отправка меняет текущее состояние на противоположное. Сервер не подтверждает фактическое состояние VPN.</p>
    </PanelCard>
  );
}
