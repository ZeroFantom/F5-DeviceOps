import { commands, names, representative, vpnToggle } from './catalog';
import { searchTerms, includesTerms } from '../../../shared/search/match.ts';
import { commandId } from '../../../config/commands.ts';
import { minimum } from '../../../config/compatibility';
import { appHelp, managedApp, mediaCommand } from './DesktopApps';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import './command-picker.css';
type Entry = readonly [string, string];
const categories = [
  ['all', 'Все команды', 'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z'],
  ['basic', 'Рабочий стол', 'M4 4h16v12H4z M8 20h8 M12 16v4'],
  ['health', 'Диагностика', 'M3 12h4l3-7 4 14 3-7h4'],
  ['windows', 'Восстановление Windows', 'M3 5l8-2v8H3z M13 3l8-2v10h-8z M3 13h8v8l-8-2z M13 13h8v10l-8-2z'],
  [
    'network',
    'Сеть и подключения',
    'M3 9a14 14 0 0 1 18 0 M6 13a9 9 0 0 1 12 0 M9 17a4 4 0 0 1 6 0 M12 21h.01',
  ],
  ['software', 'ПО и драйверы', 'M12 3v12 M7 10l5 5 5-5 M4 17v4h16v-4'],
  [
    'launchers',
    'Игровые лаунчеры',
    'M8 7h8l4 4 1 5-3 2-4-4h-4l-4 4-3-2 1-5z M7 11v4 M5 13h4 M16 12h.01 M19 14h.01',
  ],
  ['browser', 'Браузеры', 'M3 4h18v16H3z M3 8h18 M6 6h.01 M9 6h.01'],
  [
    'rgb',
    'Подсветка',
    'M12 2v3 M12 19v3 M2 12h3 M19 12h3 M5 5l2 2 M17 17l2 2 M5 19l2-2 M17 7l2-2 M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8',
  ],
  ['power', 'Питание', 'M12 2v10 M6 5a9 9 0 1 0 12 0'],
] as const;
type Category = (typeof categories)[number][0];
function category(key: string): Category {
  if (key.startsWith('usb-reconnect-') || key.startsWith('app-check-')) return 'health';
  if (key === commandId.AppLangameCs2) return 'launchers';
  if (managedApp(key)) return 'software';
  if (mediaCommand(key)) return 'network';
  if (key.startsWith('app-')) return 'launchers';
  if (key.startsWith('rgb-')) return 'rgb';
  if (key.startsWith('restart-')) return 'power';
  if (key.startsWith('update-launcher-') || key === commandId.UpdateSteam) return 'launchers';
  if (key === commandId.FixFaceitAc || key.startsWith('update-')) return 'software';
  if (
    key.startsWith(commandId.ChromeCheck) ||
    key.startsWith('browser-') ||
    key === commandId.FixBrowserPrivacy
  )
    return 'browser';
  if (
    key === commandId.PreparationRecheck ||
    key === commandId.DeviceTestLocal ||
    key === commandId.DeviceTest ||
    key === commandId.Inventory ||
    key === commandId.FixWindowsDiagnose ||
    key.includes('diagnose') ||
    key === commandId.FixStorageHealth ||
    key.endsWith('-check') ||
    key.endsWith('-scan') ||
    key.endsWith('-verify') ||
    key.endsWith('-read')
  )
    return 'health';
  if (key.startsWith('fix-windows-')) return 'windows';
  if (key.includes('apex') || key.includes('network')) return 'network';
  return 'basic';
}
export function commandDescription(key: string) {
  if (key.startsWith('usb-reconnect-'))
    return 'Заново обнаружить USB-гарнитуру, мышь или клавиатуру без перезагрузки.';
  if (key === commandId.RgbSetupMsi)
    return 'Включить Mystic Light и отключить перезапись сторонней подсветки.';
  if (key === commandId.UpdateRgbSdk)
    return 'Установить Logitech SDK и при необходимости Microsoft Visual C++ 2013 x64.';
  if (key === commandId.RgbKeyboardRestore) return 'Вернуть штатный эффект клавиатуры.';
  if (key === commandId.UpdateKeyboardCheck)
    return 'Определить клавиатуру UCAL или ELF K649 и проверить установленное ПО.';
  if (key === commandId.UpdateKeyboardCache)
    return 'Загрузить пакеты Redragon и совместимый драйвер без установки.';
  if (key === commandId.UpdateKeyboardInstall)
    return 'Установка ПО Redragon для UCAL PRO, PRO-MAX или ELF K649 по USB.';
  if (key.startsWith('rgb-signal-')) return 'Управление подсветкой при работающем SignalRGB.';
  if (key === commandId.FixBrowserPrivacy)
    return 'Инкогнито без сохранения истории, паролей и автозаполнения.';
  if (key === commandId.FixBrowserPrivacyRollback)
    return 'Восстановить последнюю проверенную копию настроек Chrome и Edge на каждом ПК.';
  if (key === commandId.ChromeCheck)
    return 'Проверить ChromeDriver и чтение тестовой страницы в отдельном профиле Chrome';
  if (key.startsWith('chrome-check-'))
    return 'Открыть сайт в отдельном профиле Chrome и измерить время загрузки. Вкладки гостя останутся без изменений';
  if (key.startsWith('app-')) return appHelp(key);
  if (key === commandId.FixFaceitAc)
    return '«Не удалось найти указанный файл» после обновления. Закройте CS2 и античит.';
  if (key === commandId.PreparationRecheck) return 'Только чтение · SSH, BIOS и Wake-on-LAN';
  if (key === commandId.RgbSetupGhub) return 'Отключить динамическое освещение мыши в G HUB, разрешить управление подсветкой приложениям';
  if (key === commandId.RgbMsiBoard) return 'Материнская плата и синхронизированные вентиляторы';
  if (key === commandId.RgbMsiDram) return 'Только модули оперативной памяти';
  if (key === commandId.RgbKeyboardPersist) return 'Redragon UCAL PRO и PRO-MAX по USB';
  if (key.startsWith('rgb-')) return 'Выбрать цвет и применить к выбранным ПК';
  if (key === commandId.RestartFirmware) return 'Настройки UEFI откроются на месте';
  if (key === commandId.RestartPc) return 'Загрузка Windows или вход в BIOS / UEFI';
  if (key === commandId.FixNetworkStageZapret) return 'Подготовить проверенный пакет без запуска профиля';
  if (key === commandId.NetworkStopZapret)
    return 'Остановить Zapret, отключить WARP или выполнить оба действия';
  if (key === commandId.NetworkStopWarp) return 'Отключить соединение WARP';
  if (key === commandId.NetworkStopBoth) return 'Отключить соединение WARP и остановить Zapret';
  if (key === commandId.FixApexNetwork || key === commandId.FixApexNetworkRestart)
    return (
      (key === commandId.FixApexNetwork ? 'Запустить' : 'Перезапустить') +
      ' Zapret без открытия приложений. Общий профиль для Discord и YouTube. С версии ' +
      minimum.discordGateway +
      ' проверяем ответ шлюза Discord по WebSocket.'
    );
  if (key === vpnToggle) return 'Переключить VPN через LANChat: текущее состояние меняется на противоположное. F5 подтверждает отправку, а не состояние VPN.';
  if (key === commandId.FixApexWarp) return 'Сначала Zapret, затем глобальный WARP (UDP DNS) с проверкой подключения.';
  if (key === commandId.BrowserOverrides) return 'Индивидуальный режим браузеров';
  if (key.startsWith('update-launcher-')) return 'Обслуживание клиента';
  if (key.includes('repair') || key.includes('restore')) return 'Окно обслуживания Windows';
  if (key.startsWith('fix-windows-') && key !== commandId.FixWindowsDiagnose) return 'Проверка Windows';
  if (key === commandId.UpdateSoftwareScan) return 'Проверить установленные программы';
  if (key === commandId.UpdateNvidiaCheck) return 'Проверить доступность обновлений NVIDIA';
  if (key.startsWith('update-')) return 'Установка обновления';
  if (key === commandId.FixStorageHealth) return 'Проверить состояние накопителей';
  if (key === commandId.FixBootDiagnose) return 'Проверить загрузку Windows и среду восстановления';
  if (key === commandId.FixApexDiagnose) return 'Проверить установку и состояние Apex';
  if (key === commandId.FixGameNetworkDiagnose)
    return 'Проверить сайты пяти игр без изменения сети. Обновлённая служба также проверит Discord и YouTube.';
  if (key === commandId.DeviceTestLocal) return 'Локальная проверка устройств';
  if (key === commandId.Inventory) return 'Обновить информацию об оборудовании';
  if (key === commandId.DeviceTest) return 'Проверить подключённые устройства';
  if (key === commandId.AgentFullscreen) return 'Показать локальный интерфейс F5';
  if (key === 'process-close') return 'Один ПК · закрыть окно приложения по имени или PID';
  return 'Проверка состояния выбранных станций';
}
function Glyph({ path }: { path: string }) {
  return (
    <svg
      aria-hidden="true"
      width="20"
      height="20"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.6"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={path} />
    </svg>
  );
}
export function CommandPicker({
  entries,
  value,
  onChange,
  disabled = false,
  showAll = false,
  linuxOnly = false,
  search = {},
}: {
  linuxOnly?: boolean;
  search?: Record<string, string>;
  showAll?: boolean;
  entries: readonly Entry[];
  value: string;
  onChange: (key: string) => void;
  disabled?: boolean;
}) {
  const active = representative(value);
  const [group, setGroup] = useState<Category>(() => (showAll || !active ? 'all' : category(active))),
    [query, setQuery] = useState('');
  useEffect(() => {
    if (active) setGroup((old) => (old === 'all' ? old : category(active)));
  }, [active]);
  const q = query.trim().toLowerCase();
  const list = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    if (list.current) list.current.scrollTop = 0;
  }, [showAll, group, q]);
  // Reveal the chosen action inside the simple-mode list without scrolling past the PC selector.
  useLayoutEffect(() => {
    const grid = list.current;
    if (!grid) return;
    const reveal = () => {
      const selected = grid.querySelector('[aria-pressed=true]');
      if (!selected) return;
      const item = selected.getBoundingClientRect(),
        box = grid.getBoundingClientRect();
      if (item.bottom > box.bottom) grid.scrollTop += item.bottom - box.bottom + grid.clientTop;
      else if (item.top < box.top) grid.scrollTop += item.top - box.top - grid.clientTop;
    };
    reveal();
    // Descriptions wrap when the layout changes. Keep the active command fully visible.
    let width = grid.clientWidth;
    const observer = new ResizeObserver(() => {
      if (width === grid.clientWidth) return;
      width = grid.clientWidth;
      reveal();
    });
    observer.observe(grid);
    return () => observer.disconnect();
  }, [showAll, value]);
  // The card represents a family. Search, inspector and dispatch must refer to the same member.
  function matches(query: string, filter: Category) {
    const terms = searchTerms(query);
    return entries.flatMap(([label, key]) => {
      if (!terms.length && filter !== 'all' && category(key) !== filter) return [];
      if (terms.length && !includesTerms([label, key, commandDescription(key), search[key]].join(' '), terms))
        return [];
      const variants = terms.length
        ? commands.filter(([name, id]) => representative(id) === key && includesTerms([label, name, id].join(' '), terms))
        : [];
      const selected = key === active && (!variants.length || variants.some(([, id]) => id === value));
      const target = selected ? value : variants[0]?.[1] || key;
      return [{ label, key, target, selected }];
    });
  }
  const found = matches(q, group);
  // A mention in another action's help must not shadow a unique command title.
  // Enter selects the form only. Two matching titles still require an explicit choice.
  const terms = searchTerms(q);
  const titleMatches = terms.length ? found.filter(entry => includesTerms(entry.label, terms)) : [];
  const keyboardChoice = found.length === 1 ? found[0] : titleMatches.length === 1 ? titleMatches[0] : null;
  function filter(query: string, category: Category) {
    setQuery(query);
    setGroup(category);
    if (value && !matches(query, category).some((entry) => entry.selected)) onChange('');
  }
  // An explicit choice in the inspector supersedes a narrower text filter.
  useLayoutEffect(() => {
    if (q && value && !found.some((entry) => entry.selected)) setQuery('');
  }, [q, value, found]);
  const counts = (id: Category) =>
    id === 'all' ? entries.length : entries.filter((x) => category(x[1]) === id).length;
  return (
    <div className="command-picker">
      {linuxOnly ? (
        <div className="command-picker-header">
          <div>
            <h3>Действия для Linux</h3>
            <small>
              {entries.some(([, key]) => key === commandId.RgbPc)
                ? 'Подсветка через OpenRGB SDK.'
                : entries.length === 1
                  ? 'Для агента без окна доступна только инвентаризация.'
                  : 'Команды для графического сеанса.'}
            </small>
          </div>
        </div>
      ) : (
        <>
          <div className="command-picker-header">
            <div>
              <h3>Каталог действий</h3>
              <small>Доступно · {entries.length}</small>
            </div>
            <input
              aria-label="Поиск команды"
              type="search"
              placeholder="Найти действие…"
              disabled={disabled}
              onKeyDown={(e) => {
                if (e.key === 'Escape') filter('', group);
                if (e.key === 'Enter' && !e.nativeEvent.isComposing && keyboardChoice) {
                  e.preventDefault();
                  onChange(keyboardChoice.target);
                  setQuery('');
                }
              }}
              value={query}
              onChange={(e) => filter(e.target.value, group)}
            />
          </div>
        </>
      )}
      <div className="command-browser" data-linux={linuxOnly}>
        {!linuxOnly && (
          <>
          <div className="command-categories" role="group" aria-label="Категории команд">
            <small className="command-category-heading">Группы действий</small>
            {categories
              .filter(([id]) => counts(id) > 0)
              .map(([id, label, path]) => (
                <button
                  type="button"
                  className="command-category"
                  key={id}
                  aria-label={label}
                  aria-pressed={!q && group === id}
                  disabled={disabled}
                  onClick={() => filter('', id)}
                >
                  <Glyph path={path} />
                  <span>{label}</span>
                  <small>{counts(id)}</small>
                </button>
              ))}
          </div>
          <div className="command-category-select">
            <label>
              Группа действий
              <select aria-label="Группа действий" value={group} disabled={disabled}
                onChange={(e) => filter('', e.target.value as Category)}>
                {categories.filter(([id]) => counts(id)>0).map(([id,label]) => <option key={id} value={id}>{label} · {counts(id)}</option>)}
              </select>
            </label>
          </div>
          </>
        )}
        <div className="command-results">
          {!linuxOnly && <div className="command-list-title">
            <strong>{q ? 'Результаты поиска' : categories.find((x) => x[0] === group)?.[1]}</strong>
            <small>Найдено · {found.length}</small>
          </div>}
      <div className="command-grid" ref={list} role="group" aria-label="Выбор команды">
        {found.map(({ label, key, target, selected }) => (
          <button
            type="button"
            key={key}
            className="command-card"
            data-command={target}
            aria-label={label}
            aria-pressed={selected}
            aria-description={names.get(target)}
            disabled={disabled}
            onClick={() => onChange(target)}
          >
            <span className="command-glyph">
              <Glyph path={categories.find((x) => x[0] === category(key))![2]} />
            </span>
            <span className="command-text">
              <strong>{label}</strong>
              <small className="command-description">
                {(selected || target !== key) && names.get(target) !== label ? names.get(target) + ' · ' : ''}
                {commandDescription(target)}
              </small>
            </span>
            <span className="command-check" aria-hidden="true">
              {selected ? '✓' : ''}
            </span>
          </button>
        ))}
      </div>
      {!found.length && <p>Ничего не найдено. Попробуйте другое название команды.</p>}
        </div>
      </div>
    </div>
  );
}
const presets = [
  '#FFFFFF',
  '#FF405F',
  '#FF8A35',
  '#F9DF48',
  '#45E8A2',
  '#38D6FF',
  '#587CFF',
  '#AC9BFF',
  '#E45DFF',
  '#FF91C4',
  '#000000',
];
export function CommandColorPicker({
  value,
  onChange,
  disabled = false,
  label = 'Цвет подсветки',
}: {
  value: string;
  onChange: (color: string) => void;
  disabled?: boolean;
  label?: string;
}) {
  const [hex, setHex] = useState(value.toUpperCase());
  useEffect(() => setHex(value.toUpperCase()), [value]);
  const valid = /^#[0-9A-Fa-f]{6}$/.test(hex);
  function select(next: string) {
    setHex(next.toUpperCase());
    onChange(next.toLowerCase());
  }
  return (
    <div className="rgb-picker" role="group" aria-label={label}>
      <div className="rgb-main">
        <label className="rgb-native">
          <span>{label}</span>
          <input
            type="color"
            aria-label={label}
            value={value}
            disabled={disabled}
            onChange={(e) => select(e.target.value)}
          />
        </label>
        <label className="rgb-hex">
          <span>HEX</span>
          <input
            aria-label="HEX цвета"
            spellCheck={false}
            autoComplete="off"
            maxLength={7}
            value={hex}
            disabled={disabled}
            aria-invalid={!valid}
            onChange={(e) => {
              const v = e.target.value.toUpperCase();
              setHex(v);
              if (/^#[0-9A-F]{6}$/.test(v)) onChange(v.toLowerCase());
            }}
            onBlur={() => {
              if (!valid) setHex(value.toUpperCase());
            }}
          />
        </label>
        <div className="rgb-preview">
          <svg
            aria-label={'Предпросмотр ' + value.toUpperCase()}
            role="img"
            viewBox="0 0 70 40"
            width="70"
            height="40"
          >
            <rect
              x="1"
              y="1"
              width="68"
              height="38"
              rx="10"
              fill={value}
              stroke="currentColor"
              strokeOpacity=".2"
            />
          </svg>
          <small>Предпросмотр</small>
        </div>
      </div>
      <div className="rgb-presets" role="group" aria-label="Готовые цвета">
        {presets.map((c) => (
          <button
            type="button"
            className="rgb-swatch"
            key={c}
            aria-label={'Цвет ' + c}
            aria-pressed={value.toUpperCase() === c}
            disabled={disabled}
            onClick={() => select(c)}
          >
            <svg width="26" height="26" viewBox="0 0 26 26" aria-hidden="true">
              <rect
                x="1"
                y="1"
                width="24"
                height="24"
                rx="7"
                fill={c}
                stroke="currentColor"
                strokeOpacity=".23"
              />
            </svg>
          </button>
        ))}
      </div>
    </div>
  );
}
