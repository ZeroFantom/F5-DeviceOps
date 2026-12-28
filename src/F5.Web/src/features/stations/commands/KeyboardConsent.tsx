import { useLayoutEffect, useRef, useState } from 'react';
import { releaseVersion } from '../../../config/release';
import { ucalKeyboard } from '../../hardware/peripherals/PeripheralPresencePanel';
import type { Pc } from '../types';
import type { Session } from '../../../shared/api/api';
import { UcalPackage, elfInstance, isElf, missingElfInstance } from '../lighting/UcalPackage';

function model(pc: Pc) {
  const keys = pc.snapshot?.devices?.filter((d) => d.class === 'Keyboard');
  if (keys?.length !== 1 || keys[0].status !== 'OK') return null;
  const name = keys[0].name;
  return isElf(name) || ucalKeyboard({ name, kind: 'keyboard' }) ? name : null;
}

/** Mirror UCAL hardware and desktop checks. Service will recheck the device before installation. */
export function keyboardIssue(pc: Pc) {
  if (pc.serverHost) return 'На сервере установка недоступна.';
  if (!pc.online || pc.snapshot?.agentVersion !== releaseVersion || !pc.remoteCommands)
    return 'Нужен актуальный агент с разрешением на удалённые команды.';
  if (pc.appsStatus !== 'ready') return 'Требуется свободный рабочий стол.';
  if (pc.snapshot.inventoryError || !model(pc))
    return 'Нужна одна исправная клавиатура UCAL PRO или PRO-MAX либо ELF K649 по USB.';
  if (isElf(model(pc)) && !elfInstance(pc.snapshot.elfInstance)) return missingElfInstance;
  return null;
}

/** Bind consent to both the station and the observed model. Revoke it when either changes. */
export function useKeyboardConsent(active: boolean, pcs: Pc[], session: Session) {
  const elfStations = pcs.filter((pc) => isElf(model(pc)));
  const instances = elfStations.map((pc) => [pc.id, elfInstance(pc.snapshot?.elfInstance)] as const);
  const key = active && pcs.length && instances.every(([, value]) => value)
    ? JSON.stringify([pcs.map((pc) => [pc.id, model(pc)]), instances]) : null;
  const [approved, approve] = useState(false);
  const revision = useRef(0);
  useLayoutEffect(() => {
    approve(false);
    return () => {
      revision.current++;
    };
  }, [key, session]);
  return {
    revision,
    elfStations: elfStations.length ? Object.fromEntries(instances) : undefined,
    accepted: !!key && approved,
    clear: () => approve(false),
    control: active && (
      <div className="settings-form">
        <UcalPackage elf={elfStations.length > 0} ucal={pcs.length > elfStations.length} />
        {elfStations.length > 0 && <strong>Проверить ELF на {elfStations.map((pc) => pc.name).join(', ')}</strong>}
        <label className="check-label">
          <input
            type="checkbox"
            autoComplete="off"
            disabled={!key}
            checked={!!key && approved}
            onChange={(e) => approve(e.target.checked)}
          />
          {elfStations.length > 0 && 'Сверил наклейки ELF K649PY-RGB. '}Разрешаю однократную установку ПО Redragon без цифровой подписи после проверки SHA-256 на{' '}
          {pcs.length} ПК
        </label>
      </div>
    ),
  };
}
