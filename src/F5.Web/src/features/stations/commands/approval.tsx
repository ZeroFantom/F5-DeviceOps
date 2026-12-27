import { commandId } from '../../../config/commands.ts';
import { vendorVersions } from '../../../config/vendors';
import { type PageProps } from '../../../shared/hooks/useResource';
import { panelVersion } from '../../../config/compatibility';
import { useLayoutEffect, useRef, useState } from 'react';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { linuxMode } from '../../../shared/stations/LinuxStation';
import { controllerNotice, supportsBoardAndDram, zones } from '../../policies/PolicyColors';
import { workerReason } from '../StationReadiness';
import type { Pc } from '../types';
import { openDevice } from './special';
import { keyboardColors, vendorUpdates } from './catalog';

export const ghubSetupHelp =
  'На карточке мыши агент выключит динамическое освещение Windows, если оно включено. Если кнопки нет, пропустит этот шаг. Затем разрешит приложениям управлять подсветкой и снимет постоянный профиль. Окно G HUB может выйти на передний план.';
export const mouseHelp =
  'Агент проверит настройки G HUB до трёх раз. При расхождениях на свободном ПК он проверит динамическое освещение Windows на карточке мыши, отключит его при необходимости, включит игровую подсветку и снимет постоянный профиль. На передачу цвета через Logitech LED SDK отводится ещё до трёх попыток.';
const mouseApproval =
  'На свободных ПК Windows разрешить обновление уже установленного G HUB перед сменой цвета? F5 запустит его при подтверждении новой версии в каталоге Logitech и на станции. Окно G HUB может выйти на передний план. Если обновление не подтверждено, F5 сразу перейдёт к подсветке.';
export const msiHelp =
  'Для платы и памяти агент сначала попробует MSI Center. При ошибке он закроет MSI Center и запустит OpenRGB в трее.';
export const keyboardHelp =
  'Агент проверит Redragon UCAL PRO или PRO-MAX по USB и запомнит цвет для восстановления после перезагрузки.';
export const colorJob = (key: string) =>
  key === commandId.RgbPc ||
  key === commandId.RgbKeyboard ||
  key === openDevice ||
  zones.some((z) => z.kind === key);
/** Проверяет совместимость конкретной зоны подсветки с отчётом и версией агента. */
export function rgbIssue(p: Pc, key: string) {
  const release = panelVersion();
  if (keyboardColors.has(key)) {
    if (linuxMode(p) || !release || p.snapshot?.agentVersion !== release)
      return 'Для клавиатуры нужен актуальный агент Windows.';
    if (!p.policyRgbReady) return 'Проверьте разрешение на подсветку клавиатуры.';
  }
  if (key === commandId.RgbPc && !linuxMode(p)) return 'Выберите плату или память.';
  if (key.startsWith('rgb-msi-') && (linuxMode(p) || !supportsBoardAndDram(p.snapshot)))
    return 'Обновите агент Windows и дождитесь отчёта о подсветке.';
  return '';
}
const afterGameHelp =
  'F5 подождёт свободного рабочего стола до 30 минут. Если ПК уже свободен, установка может начаться сразу. До запуска задание можно отменить в истории команд.';
/** Объясняет, почему на этой станции недоступно отложенное обновление. */
export function afterGameIssue(pc: Pc) {
  const release = panelVersion();
  if (linuxMode(pc) || !/Windows/i.test(pc.snapshot?.os || '') || !pc.online || !pc.serviceOnline)
    return 'Нужен ПК Windows с агентом и службой в сети.';
  if (!release || pc.serviceVersion !== release || pc.snapshot?.agentVersion !== release)
    return 'Обновите агент и службу Windows до версии панели.';
  return pc.automationStatus === 'occupied' ? null : workerReason(pc);
}
/** A deferred update is approved only for the current session, command and set of eligible stations. */
export function useAfterGame(
  selection: Pc | Pc[] | undefined,
  kind: string,
  session: PageProps['session'],
  blocked: boolean,
) {
  const [requested, setRequested] = useState(false);
  const pcs = Array.isArray(selection) ? selection : selection ? [selection] : [];
  const eligible = pcs.filter((pc) => !afterGameIssue(pc));
  const reason = !pcs.length
    ? 'Выберите ПК.'
    : blocked
      ? 'Дождитесь готовности станции.'
      : !eligible.length
        ? afterGameIssue(pcs[0])
        : null;
  const target =
    vendorUpdates.has(kind) && !reason
      ? eligible
          .map((pc) => pc.id)
          .sort()
          .join(',') +
        ':' +
        kind
      : null;
  const revision = useRef(0);
  useLayoutEffect(() => {
    setRequested(false);
    return () => {
      revision.current++;
    };
  }, [target, session]);
  const checked = !!target && requested;
  return {
    checked,
    revision,
    clear: () => setRequested(false),
    message: checked ? '\n\nВыполнить после игры. ' + afterGameHelp : '',
    control: (
      <div className="after-game">
        <label>
          <input
            type="checkbox"
            autoComplete="off"
            disabled={!target}
            checked={checked}
            onChange={(e) => setRequested(e.target.checked)}
          />
          Выполнить после игры
        </label>
        <small>{reason || afterGameHelp}</small>
      </div>
    ),
  };
}
export const appData =
  'NVIDIA получит сведения о конфигурации ПК, установленных играх и приложениях, настройках, производительности, регионе и использовании NVIDIA App.';
export const appManual = 'Без разрешения в панели решение по лицензии и передаче данных принимают на ПК.';
/** Запрашивает отдельное согласие на условия NVIDIA перед установкой приложения. */
export function NvidiaAppTerms({
  name,
  checked,
  change,
}: {
  name?: string;
  checked: boolean;
  change: (value: boolean) => void;
}) {
  return (
    <section className="nvidia-app-terms" aria-label="Условия NVIDIA App">
      <strong>NVIDIA App {vendorVersions.nvidiaApp} · без драйвера</strong>
      <span>{appData}</span>
      <div>
        <a
          href="https://www.nvidia.com/en-us/software/nvidia-app/terms/"
          target="_blank"
          rel="noopener noreferrer"
        >
          Лицензия NVIDIA App
        </a>
        <a
          href="https://www.nvidia.com/ru-ru/about-nvidia/privacy-policy/"
          target="_blank"
          rel="noopener noreferrer"
        >
          Политика конфиденциальности
        </a>
      </div>
      <label>
        <input
          type="checkbox"
          autoComplete="off"
          checked={checked}
          disabled={!name}
          onChange={(e) => change(e.target.checked)}
        />
        <span>
          Принимаю условия лицензии и разрешаю передачу данных NVIDIA для этой установки
          {name ? ' на ' + name : ''}.
        </span>
      </label>
      <small>
        {checked
          ? 'Worker подтвердит согласие в проверенном установщике один раз. Другие версии и условия подтвердите на ПК.'
          : appManual}
      </small>
    </section>
  );
}
export const nvidiaBundleScope =
  'Если драйвер актуален, установка не запускается. При наличии актуальной NVIDIA App F5 проверит «Драйверы» и попробует обновить указанную версию Game Ready через приложение. После начала обновления второй установщик не запускается. Для проверенного пакета Game Ready ' +
  vendorVersions.gameReady +
  ' Worker выберет драйвер и NVIDIA App, прокрутит соглашение и примет условия. Другие версии и новые условия подтвердите на ПК. При первом запуске F5 выберет Game Ready, отключит автооптимизацию игр и пропустит вход. Старый Worker может запросить подтверждение на ПК.';
/** Keep vendor consent separate from the generic confirmation payload. */
export async function approveCommand(
  kind: string,
  message: string,
  windows = false,
): Promise<{ confirmNvidiaBundle?: true; confirmGHubBeforeMouse?: true } | null> {
  if (kind === commandId.FixApexWarp)
    message += '\n\nWARP переключится в глобальный режим с DNS по UDP. Связь со станцией может временно прерваться.';
  if (kind === commandId.RgbSetupGhub) message += '\n\n' + ghubSetupHelp;
  if (windows && colorJob(kind)) message += '\n\n' + controllerNotice;
  if (kind === commandId.RgbMouse && windows)
    return (await askConfirm(message + '\n\n' + mouseApproval + '\n\n' + mouseHelp))
      ? { confirmGHubBeforeMouse: true }
      : null;
  if (kind !== commandId.UpdateNvidiaDriver) return (await askConfirm(message)) ? {} : null;
  const consent =
    'Нажимая «Подтвердить» для Game Ready ' +
    vendorVersions.gameReady +
    ' и NVIDIA App, вы разрешаете установку на выбранных ПК, принимаете условия лицензии NVIDIA и соглашаетесь передавать NVIDIA данные о конфигурации ПК, приложениях, производительности, регионе и использовании NVIDIA App.';
  if (!(await askConfirm(consent + '\n\n' + message + '\n\n' + nvidiaBundleScope))) return null;
  return { confirmNvidiaBundle: true };
}
