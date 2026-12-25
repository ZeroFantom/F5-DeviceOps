import { useEffect, useRef, useState } from 'react';
import {
  AppWindow,
  Folder,
  FolderUser,
  Globe,
  ImageOff,
  ImagePlus,
  Maximize2,
  Minimize2,
  Minus,
  Monitor,
  Network,
  Plus,
  RotateCcw,
  Save,
  Scan,
  Settings2,
  Trash2,
  Undo2,
} from 'lucide-react';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import { ProgramPicker, type Program } from './DesktopTargets';
import { useDesktopZoom } from './DesktopZoom';

type Icon = {
  key: string;
  x: number;
  y: number;
  folder?: boolean;
  newKey?: string;
  originalTarget?: string;
  target?: string;
  originalIconPng?: string;
  iconPng?: string;
  useTargetIcon?: boolean;
};

export async function raster(file: File, wallpaper: boolean) {
  if (!['image/png', 'image/webp', 'image/jpeg'].includes(file.type) || file.size > 20 * 1024 * 1024)
    throw Error();
  const bitmap = await createImageBitmap(file);
  try {
    if (bitmap.width * bitmap.height > 48e6) throw Error();
    const canvas = document.createElement('canvas');
    const scale = Math.min(
      1,
      (wallpaper ? 3840 : 96) / bitmap.width,
      (wallpaper ? 2160 : 96) / bitmap.height,
    );
    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    const ctx = canvas.getContext('2d');
    if (!ctx) throw Error();
    ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    for (const q of [0.9, 0.76, 0.62, 0.48]) {
      const data = canvas.toDataURL(wallpaper ? 'image/jpeg' : 'image/png', q).split(',')[1];
      if (data && atob(data).length <= (wallpaper ? 3 * 1024 * 1024 : 65536)) return data;
    }
    throw Error();
  } finally {
    bitmap.close();
  }
}

// Use canvas instead of adding data: or blob: origins to the admin panel CSP.
export function Picture({ data, wallpaper = false }: { data: string; wallpaper?: boolean }) {
  const ref = useRef<HTMLCanvasElement>(null);
  const [unreadable, setUnreadable] = useState<string>();
  useEffect(() => {
    let mounted = true;
    async function draw() {
      const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
      const image = await createImageBitmap(
        new Blob([bytes], { type: wallpaper ? 'image/jpeg' : 'image/png' }),
      );
      try {
        if (!mounted || !ref.current) return;
        const c = ref.current;
        c.width = image.width;
        c.height = image.height;
        c.getContext('2d')?.drawImage(image, 0, 0);
      } finally {
        image.close();
      }
    }
    setUnreadable(undefined);
    void draw().catch(() => {
      if (mounted) setUnreadable(data);
    });
    return () => {
      mounted = false;
    };
  }, [data, wallpaper]);
  return unreadable === data ? (
    <ImageOff aria-label="Ошибка загрузки изображения" />
  ) : (
    <canvas aria-hidden ref={ref} />
  );
}
export type Grid = {
  width: number;
  height: number;
  stepX: number;
  stepY: number;
  icons: Icon[];
  systemIcons?: Icon[] | null;
  programs?: Program[] | null;
};
const extension = (key: string) => key.match(/\.(lnk|url)$/i)?.[0] || '';
const title = (i: Icon) => (i.folder ? i.key : (i.newKey ?? i.key).replace(/\.(lnk|url)$/i, ''));

/** Display the same captured image or shell placeholder in the map, editor and inspector. */
export function ShortcutImage({ icon }: { icon: Icon }) {
  if (icon.folder) return <Folder className="desk-folder" />;
  const png = !icon.useTargetIcon && (icon.iconPng || icon.originalIconPng);
  if (png) return <Picture data={png} />;
  const Glyph = extension(icon.key).toLowerCase() === '.url' ? Globe : AppWindow;
  return <Glyph aria-label={icon.useTargetIcon ? 'Значок с целевого ПК' : 'Значок отсутствует в эталоне'} />;
}

const shellIcons: Record<string, [string, typeof Monitor]> = {
  recycleBin: ['Корзина', Trash2],
  computer: ['Этот компьютер', Monitor],
  network: ['Сеть', Network],
  controlPanel: ['Панель управления', Settings2],
  userFiles: ['Файлы пользователя', FolderUser],
};

/** Localized captions for Windows shell objects, independent of the station's display language. */
export function shellIconName(key: string) {
  return shellIcons[key]?.[0] ?? key;
}

/** Keep system objects outside the editable array and out of shortcut rename and deletion requests. */
export function SystemLayer({ grid, size, showNames }: { grid: Grid; size?: number; showNames?: boolean }) {
  return grid.systemIcons?.map((icon) => {
    const name = shellIconName(icon.key);
    const Glyph = shellIcons[icon.key]?.[1] ?? Monitor;
    const image = icon.originalIconPng ? <Picture data={icon.originalIconPng} /> : <Glyph />;
    return (
      <span
        data-system={icon.key}
        key={icon.key}
        role="img"
        aria-label={name}
        title={name + ' · системный значок Windows'}
        className={size ? 'desktop-icon' : undefined}
        style={positionStyle(grid, icon)}
      >
        {size ? <i style={{ width: size, height: size }}>{image}</i> : image}
        {showNames && <span>{name}</span>}
      </span>
    );
  });
}

// Explorer may have freely placed icons. Its exact offsets survive viewing, zoom and unrelated edits.
export function positionStyle(g: Grid, i: Icon) {
  return {
    left: (i.x * 100) / g.width + '%',
    top: (i.y * 100) / g.height + '%',
    width: (Math.min(g.stepX, g.width - i.x) * 100) / g.width + '%',
    height: (Math.min(g.stepY, g.height - i.y) * 100) / g.height + '%',
  };
}

export function DesktopEditor({
  grid,
  programs,
  pc,
  excluded,
  toggle,
  save,
  cancel,
  busy,
}: {
  programs: Program[];
  pc: string;
  grid: Grid;
  excluded: string[];
  toggle: (key: string) => void;
  save: (icons: Icon[]) => void;
  cancel: () => void;
  busy: boolean;
}) {
  const [initial] = useState(grid.icons),
    [icons, setIcons] = useState(initial),
    [selected, select] = useState(0);
  const [expanded, expand] = useState(false),
    editor = useRef<HTMLElement>(null);
  useEffect(() => {
    function sync() {
      expand(document.fullscreenElement === editor.current);
    }
    document.addEventListener('fullscreenchange', sync);
    return () => document.removeEventListener('fullscreenchange', sync);
  }, []);
  const [history, setHistory] = useState<Icon[][]>([]);
  const [blocked, setBlocked] = useState<{ index: number; name: string }>();
  const drag = useRef<{ index: number; start: Icon[]; id: number; left: number; top: number } | null>(null);
  const { board, viewport, scale, zoom, fit, min, max, fitted, mousePan, reveal } = useDesktopZoom(
    grid,
    selected,
  );
  const cols = Math.max(1, Math.floor(grid.width / grid.stepX)),
    rows = Math.max(1, Math.floor(grid.height / grid.stepY));
  const width = Math.floor(grid.width * scale),
    height = Math.floor(grid.height * scale);
  const cellW = (width * grid.stepX) / grid.width,
    cellH = (height * grid.stepY) / grid.height;
  const showNames = cellW >= 28 && cellH >= 35;
  const size = Math.max(6, Math.floor(Math.min(56, cellW * 0.7, cellH * (showNames ? 0.48 : 0.76))));
  const current = icons[selected],
    ext = current.folder ? '' : extension(current.key);
  const [uploading, setUploading] = useState(false),
    [uploadError, setUploadError] = useState('');
  const names = icons.map((i) => (i.newKey ?? i.key).toLowerCase());
  const invalid = icons.find(
    (i) =>
      i.newKey != null &&
      (!title(i).trim() ||
        /[<>:"/\\|?*]|[. ]$/.test(title(i)) ||
        /^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)/i.test(title(i))),
  );
  const error = invalid
    ? 'Проверьте имя ярлыка ' + invalid.key
    : new Set(names).size !== names.length
      ? 'Два значка с одинаковым именем.'
      : '';
  function remember(before: Icon[]) {
    setHistory((h) => [...h.slice(-49), before]);
  }
  async function setImage(file?: File) {
    if (!file) return;
    setUploading(true);
    setUploadError('');
    try {
      const png = await raster(file, false);
      remember(icons);
      setIcons((old) =>
        old.map((icon, n) => (n === selected ? { ...icon, iconPng: png, useTargetIcon: undefined } : icon)),
      );
    } catch {
      setUploadError('Выберите PNG, JPEG или WebP до 20 МиБ.');
    } finally {
      setUploading(false);
    }
  }
  function move(start: Icon[], index: number, dx: number, dy: number, fine: boolean) {
    const origin = start[index];
    const offset = (p: number, delta: number, extent: number, step: number) =>
      Math.max(
        0,
        Math.min(
          Math.max(p, extent - step),
          p + (fine ? Math.round(delta) : Math.round(delta / step) * step),
        ),
      );
    const x = offset(origin.x, dx, grid.width, grid.stepX),
      y = offset(origin.y, dy, grid.height, grid.stepY);
    const overlaps = (icon: Icon) =>
      Math.abs(icon.x - x) < grid.stepX / 2 && Math.abs(icon.y - y) < grid.stepY / 2;
    const occupied = grid.systemIcons?.find(overlaps);
    setBlocked(occupied ? { index, name: shellIconName(occupied.key) } : undefined);
    if (occupied || (x === origin.x && y === origin.y)) {
      setIcons(start);
      return false;
    }
    const other = start.findIndex((icon, n) => n !== index && overlaps(icon));
    setIcons(
      start.map((i, n) =>
        n === index ? { ...i, x, y } : n === other ? { ...i, x: origin.x, y: origin.y } : i,
      ),
    );
    return true;
  }
  function changeTarget(target: string) {
    setIcons((old) =>
      old.map((i, n) =>
        n === selected ? { ...i, target: target === i.originalTarget ? undefined : target } : i,
      ),
    );
  }
  const path = current.target ?? current.originalTarget ?? '',
    steam = ext.toLowerCase() === '.url';
  const activePng = current.iconPng || current.originalIconPng;
  const ScrollIcon = expanded ? Minimize2 : Maximize2;
  return (
    <section className="desktop-editor" ref={editor} aria-label="Редактор сетки">
      <div className="desk-tools">
        <h3>
          Сетка рабочего стола{' '}
          <small>
            {cols} × {rows}
          </small>
        </h3>
        <div role="group" aria-label="Масштаб сетки" className="desk-scale">
          <button
            className="secondary"
            title="Уменьшить"
            aria-label="Уменьшить"
            disabled={scale <= min}
            onClick={() => zoom(scale / 1.25)}
          >
            <Minus size={16} />
          </button>
          <input
            aria-label="Масштаб"
            type="range"
            min={min}
            max={max}
            step="any"
            value={scale}
            aria-valuetext={Math.round(scale * 100) + '%'}
            onChange={(e) => zoom(e.currentTarget.valueAsNumber)}
          />
          <button
            className="secondary"
            title="Увеличить"
            aria-label="Увеличить"
            disabled={scale >= max}
            onClick={() => zoom(scale * 1.25)}
          >
            <Plus size={16} />
          </button>
          <button
            className="secondary"
            title="Исходный размер"
            aria-label="Масштаб 100%"
            onClick={() => zoom(1)}
          >
            {Math.round(scale * 100)}%
          </button>
          <button
            className="secondary"
            aria-pressed={fitted}
            title={'Вписать целиком · ' + Math.round(fit * 100) + '%'}
            onClick={() => zoom(null)}
          >
            <Scan size={16} />
            Вписать
          </button>
          {document.fullscreenEnabled && (
            <button
              className="secondary"
              aria-label={expanded ? 'Свернуть редактор' : 'На весь экран'}
              title={expanded ? 'Свернуть редактор' : 'На весь экран'}
              onClick={() =>
                void (expanded ? document.exitFullscreen() : editor.current!.requestFullscreen()).catch(() =>
                  setUploadError('Браузер заблокировал полноэкранный режим.'),
                )
              }
            >
              <ScrollIcon size={16} />
            </button>
          )}
        </div>
        <button
          className="secondary"
          aria-label="Отменить шаг"
          title="Отменить шаг"
          disabled={busy || !history.length}
          onClick={() => {
            setIcons(history.at(-1)!);
            setHistory(history.slice(0, -1));
            requestAnimationFrame(() => reveal(selected));
          }}
        >
          <Undo2 size={16} />
        </button>
      </div>
      <div className="desktop-editor-main">
        <div className="desktop-stage">
          <div
            className="desktop-scroll"
            ref={viewport}
            {...mousePan}
            tabIndex={0}
            role="region"
            aria-label="Поле ярлыков"
            data-pan={scale > fit}
          >
            <div
              className="desktop-board"
              ref={board}
              style={{ width, height, backgroundSize: cellW + 'px ' + cellH + 'px' }}
            >
              {icons.map((icon, n) => {
                return (
                  <button
                    type="button"
                    className="desktop-icon"
                    disabled={busy}
                    key={icon.key}
                    aria-label={icon.newKey ?? icon.key}
                    aria-pressed={selected === n}
                    data-excluded={excluded.includes(icon.key)}
                    data-folder={icon.folder}
                    title={icon.newKey ?? icon.key}
                    style={{
                      ...positionStyle(grid, icon),
                      fontSize: Math.min(13, Math.max(10, cellW * 0.16)),
                    }}
                    onFocus={() => select(n)}
                    onClick={() => select(n)}
                    onPointerDown={(e) => {
                      if (e.button !== 0 || drag.current) return;
                      drag.current = {
                        index: n,
                        start: icons,
                        id: e.pointerId,
                        left: e.clientX,
                        top: e.clientY,
                      };
                      e.currentTarget.setPointerCapture(e.pointerId);
                      select(n);
                    }}
                    onPointerMove={(e) => {
                      const d = drag.current,
                        r = board.current?.getBoundingClientRect();
                      if (!d || d.id !== e.pointerId || !r) return;
                      move(
                        d.start,
                        d.index,
                        ((e.clientX - d.left) * grid.width) / r.width,
                        ((e.clientY - d.top) * grid.height) / r.height,
                        e.shiftKey,
                      );
                    }}
                    onLostPointerCapture={(e) => {
                      const d = drag.current;
                      if (d?.id === e.pointerId) {
                        if (d.start !== icons) remember(d.start);
                        drag.current = null;
                      }
                    }}
                    onPointerCancel={() => {
                      if (drag.current) setIcons(drag.current.start);
                      drag.current = null;
                    }}
                    onKeyDown={(e) => {
                      const delta: Record<string, number[]> = {
                        ArrowLeft: [-1, 0],
                        ArrowRight: [1, 0],
                        ArrowUp: [0, -1],
                        ArrowDown: [0, 1],
                      };
                      if (!delta[e.key]) return;
                      e.preventDefault();
                      const moved = move(
                        icons,
                        n,
                        delta[e.key][0] * (e.shiftKey ? 1 : grid.stepX),
                        delta[e.key][1] * (e.shiftKey ? 1 : grid.stepY),
                        e.shiftKey,
                      );
                      if (moved) remember(icons);
                      requestAnimationFrame(() => reveal(n));
                    }}
                  >
                    <i style={{ width: size, height: size }}>
                      <ShortcutImage icon={icon} />
                    </i>
                    {showNames && <span data-compact={cellW < 58 || cellH < 60}>{title(icon)}</span>}
                  </button>
                );
              })}
              <SystemLayer grid={grid} size={size} showNames={showNames} />
            </div>
          </div>
          <div className="desk-stage-footer">
            {blocked?.index === selected ? (
              <small role="status" className="desk-warning">
                Место занято системным значком «{blocked.name}»
              </small>
            ) : (
              <small>Перетаскивание или стрелки · с Shift по пикселям</small>
            )}
            <small>Ctrl + колесо · масштаб</small>
          </div>
        </div>
        <aside>
          <div className="desk-current">
            <ShortcutImage icon={current} />
            <div>
              <strong>{current.key}</strong>
              <small>
                X {current.x} · Y {current.y} пикс.
              </small>
            </div>
          </div>
          {ext ? (
            <label>
              Имя ярлыка
              <input
                maxLength={176}
                disabled={busy}
                value={title(current)}
                onFocus={() => remember(icons)}
                onChange={(e) => {
                  const name = e.target.value + ext;
                  setIcons(
                    icons.map((i, n) =>
                      n === selected ? { ...i, newKey: name === i.key ? undefined : name } : i,
                    ),
                  );
                }}
              />
            </label>
          ) : (
            <p>Для этого объекта можно изменить только позицию.</p>
          )}
          {!current.folder && (
            <>
              <div className="desk-target">
                <label>
                  Цель ярлыка
                  <input
                    maxLength={260}
                    value={path}
                    disabled={busy}
                    title={path}
                    onBlur={(e) => {
                      if (!e.currentTarget.value) changeTarget(current.originalTarget || '');
                    }}
                    placeholder={steam ? 'steam://rungameid/730' : 'D:\\Games\\App\\App.exe'}
                    onFocus={() => remember(icons)}
                    onChange={(e) => changeTarget(e.target.value)}
                  />
                </label>
                <ProgramPicker
                  programs={programs}
                  pc={pc}
                  steam={steam}
                  value={path}
                  disabled={busy}
                  choose={(target) => {
                    remember(icons);
                    changeTarget(target);
                  }}
                />
                {current.target !== undefined && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() => {
                      remember(icons);
                      setIcons(icons.map((i, n) => (n === selected ? { ...i, target: undefined } : i)));
                    }}
                  >
                    <RotateCcw size={14} />
                    Исходный путь
                  </button>
                )}
              </div>
              <div className="desk-icon-actions">
                <label className="desk-file">
                  <ImagePlus size={15} />
                  Заменить значок
                  <input
                    type="file"
                    accept="image/png,image/jpeg,image/webp"
                    disabled={busy || uploading}
                    onChange={(e) => {
                      void setImage(e.target.files?.[0]);
                      e.target.value = '';
                    }}
                  />
                </label>
                {(activePng || current.useTargetIcon) && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy || uploading}
                    onClick={() => {
                      remember(icons);
                      setIcons(
                        icons.map((i, n) =>
                          n === selected
                            ? { ...i, iconPng: undefined, useTargetIcon: !i.useTargetIcon || undefined }
                            : i,
                        ),
                      );
                    }}
                  >
                    {current.useTargetIcon ? 'Исходный значок' : 'Значок приложения'}
                  </button>
                )}
              </div>
              {uploadError && <small role="alert">{uploadError}</small>}
              <div className="desk-switch">
                Применить к ПК
                <FeatureSwitch
                  label="Применить к ПК"
                  disabled={busy}
                  checked={!excluded.includes(current.key)}
                  onChange={() => toggle(current.key)}
                />
              </div>
            </>
          )}
          {error && <p role="alert">{error}</p>}
          <button disabled={busy || uploading || !!error || icons === initial} onClick={() => save(icons)}>
            <Save size={16} /> Сохранить сетку
          </button>
          <button className="secondary" disabled={uploading} onClick={cancel}>
            Закрыть без сохранения
          </button>
        </aside>
      </div>
    </section>
  );
}
