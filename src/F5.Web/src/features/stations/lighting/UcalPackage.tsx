import { ShieldAlert } from 'lucide-react';
import './UcalPackage.css';

// The service pins these two files in UcalSoftware.Vendor. They are display-only here.
export const isElf = (name?: string | null) =>
  name === 'Redragon ELF · K649-RGB' || name === 'Gaming Keyboard · USB 258A:0049 · проверить ELF K649';

export const elfInstance = (value?: string | null) =>
  value && /^[A-F0-9]{64}$/.test(value) ? value : null;
export const missingElfInstance = 'Обновите инвентаризацию. Не удалось различить подключение ELF.';

export function UcalPackage({ elf = false, ucal = !elf }: {elf?: boolean; ucal?: boolean}) {
  return (
    <div className="ucal-package">
      <strong>
        <ShieldAlert size={16} aria-hidden />
        Без цифровой подписи
      </strong>
      {elf && <small>ELF K649PY-RGB · 1.6.6. Сверьте наклейку на корпусе. У других клавиатур может быть тот же USB-код. Подсветка настраивается в программе производителя.</small>}
      <details>
        <summary>Контрольные суммы SHA-256</summary>
        <small>
          До запуска F5 проверит архив и установщик. Совпадение хеша подтверждает целостность файла, но не
          личность издателя.
        </small>
        {elf && <>
          <small>ELF · архив</small>
          <code>E1E0CA3BB524F0855C2B42D08408355A569A110533DB9AA184DF3AB3FE9B3A3E</code>
          <small>ELF · установщик</small>
          <code>730133497012ECE3CC983185653A9E89188B53B47BF22DA1165F97CFCB7F4672</code>
        </>}
        {ucal && <>
        <small>UCAL · архив</small>
        <code>BC22FF7E5FAF1D38210AEB3F77D940118DD0E3E88C054488622FA7E17BB06FD3</code>
        <small>Установщик</small>
        <code>59B278F0004FF14591DDECA1B39CBFD4B1E980BB0180C1670EDBC4CB9909FDB8</code>
        </>}
      </details>
    </div>
  );
}
