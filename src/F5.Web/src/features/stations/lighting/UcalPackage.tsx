import { ShieldAlert } from 'lucide-react';
import './UcalPackage.css';

// The service pins these two files in UcalSoftware.Vendor. They are display-only here.
export function UcalPackage() {
  return (
    <div className="ucal-package">
      <strong>
        <ShieldAlert size={16} aria-hidden />
        Без цифровой подписи
      </strong>
      <details>
        <summary>Контрольные суммы SHA-256</summary>
        <small>
          До запуска F5 проверит архив и установщик. Совпадение хеша подтверждает целостность файла, но не
          личность издателя.
        </small>
        <small>Архив</small>
        <code>BC22FF7E5FAF1D38210AEB3F77D940118DD0E3E88C054488622FA7E17BB06FD3</code>
        <small>Установщик</small>
        <code>59B278F0004FF14591DDECA1B39CBFD4B1E980BB0180C1670EDBC4CB9909FDB8</code>
      </details>
    </div>
  );
}
