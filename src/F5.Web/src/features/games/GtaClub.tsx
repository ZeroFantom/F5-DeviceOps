import { vendorVersions } from '../../config/vendors';
import { useMutation } from '../../shared/hooks/useMutation';
import { type PageProps, useResource } from '../../shared/hooks/useResource';
import { timing, limits } from '../../config/runtime';
import { useRef } from 'react';
import { Archive, Network, SlidersHorizontal, Upload } from 'lucide-react';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { Feedback } from '../../shared/ui/AdminUi';
import { adminTransfer, readAdmin, writeAdmin } from '../../shared/api/api';
import './GtaClub.css';

const builtin = '794F936613BB8B57D6A2348C651B3677C6DBF22C987D6D3EF252F6B76B5D8382';
type Options = { baseSha256: string | null; viceLink: boolean };
export function GtaClub({ disabled, ...props }: PageProps & { disabled: boolean }) {
  const options = useResource<Options>('/gta6', props, timing.poll.background);
  const file = useRef<HTMLInputElement>(null),
    save = useMutation(props);
  const current = options.data,
    locked = disabled || save.busy || options.loading || !!options.error || !current;
  async function starter(zip: File) {
    await save.run(async () => {
      if (!zip.name.toLowerCase().endsWith('.zip') || !zip.size || zip.size > limits.gtaStarter)
        throw new Error('Выберите ZIP с одним слотом SARC0011 размером до 8 МиБ.');
      if (
        !(await askConfirm(
          (current?.baseSha256 ? 'Заменить' : 'Установить') +
            ' стартовый слот GTA 6 для клуба?\n\n' +
            zip.name +
            '\nАгенты получат его при следующем запуске. Личные сохранения гостей останутся без изменений.',
        ))
      )
        return;
      await adminTransfer(
        '/gta6',
        props.session.token,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/zip' },
          body: zip,
        },
        (status) =>
          status === 400
            ? 'Нужен ZIP со слотом SARC0011 в корне. Проверьте структуру и целостность файлов.'
            : 'Не удалось сохранить клубный слот.',
      );
      options.refresh();
      const check = await readAdmin<Options>('/gta6', props.session);
      if (!check.baseSha256) throw new Error('Сервер не подтвердил установку слота.');
      if (crypto.subtle) {
        const sha = Array.from(
          new Uint8Array(await crypto.subtle.digest('SHA-256', await zip.arrayBuffer())),
          (n) => n.toString(16).padStart(2, '0'),
        )
          .join('')
          .toUpperCase();
        if (sha !== check.baseSha256)
          throw new Error('Контрольная сумма на сервере отличается. Проверьте слот.');
      }
      save.setNotice('Стартовый слот установлен для обоих вариантов запуска.');
    });
  }
  async function toggle() {
    if (!current || locked) return;
    const enabled = !current.viceLink;
    await save.run(async () => {
      if (
        !(await askConfirm(
          enabled
            ? 'Включить Vice Link ' +
                vendorVersions.viceLink +
                ' для клуба?\n\nПри расширенном запуске или создании комнаты агент скачает сторонний мод и сверит SHA-256. Сервер комнаты работает на ПК создателя по UDP 27460. Гостям нужен пароль.'
            : 'Отключить новые подключения к Vice Link? Открытые комнаты F5 закроются. Игра продолжит работать.',
        ))
      )
        return;
      await writeAdmin('/gta6/lan', props.session, { enabled, confirmed: true });
      options.refresh();
      if ((await readAdmin<Options>('/gta6', props.session)).viceLink !== enabled)
        throw new Error('Сервер не подтвердил изменение LAN.');
      save.setNotice(enabled ? 'Комнаты доступны в гостевом профиле.' : 'Комнаты отключены.');
    });
  }
  return (
    <section className="gta-club" aria-label="Настройки GTA 6 для клуба">
      <header>
        <SlidersHorizontal size={16} />
        Профиль клуба <small>Оба режима</small>
      </header>
      <div className="gta-preset">
        {['Баланс', 'PS5 Pro', 'DLSS · Качество', 'Генерация 2×', '120 FPS'].map((x) => (
          <span key={x}>{x}</span>
        ))}
      </div>
      <small>
        Агент проверит параметры перед запуском. Если EXE или DLL изменятся во время подготовки, запуск
        остановится.
      </small>
      <div className="gta-setting">
        <Archive size={18} />
        <div>
          <b>Стартовое сохранение</b>
          <small>
            {!current
              ? 'Проверяем…'
              : current.baseSha256 && current.baseSha256 !== builtin
                ? 'Слот SARC0011 · SHA-256 ' + current.baseSha256.slice(0, 12) + '…'
                : '«Конец пути» · 65 % · встроено в агент'}
          </small>
        </div>
        <input
          ref={file}
          type="file"
          hidden
          accept=".zip,application/zip"
          onChange={(event) => {
            const zip = event.currentTarget.files?.[0];
            event.currentTarget.value = '';
            if (zip && !locked) void starter(zip);
          }}
        />
        <button type="button" className="secondary" disabled={locked} onClick={() => file.current?.click()}>
          <Upload size={14} />
          {current?.baseSha256 ? 'Заменить ZIP' : 'Свой ZIP'}
        </button>
      </div>
      <div className="gta-setting">
        <Network size={18} />
        <div>
          <b>LAN · Vice Link</b>
          <small>Расширенный запуск · комнаты друзей с паролем</small>
        </div>
        <button
          type="button"
          role="switch"
          aria-label="Комнаты Vice Link"
          aria-checked={!!current?.viceLink}
          className="secondary"
          disabled={locked}
          onClick={() => void toggle()}
        >
          {current?.viceLink ? 'Включено' : 'Выключено'}
        </button>
      </div>
      <Feedback error={save.error || options.error} notice={save.notice} />
    </section>
  );
}
