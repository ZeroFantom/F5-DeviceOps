import { useEffect, useState } from 'react';
import { CircleAlert, X } from 'lucide-react';
type Field = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
const isField = (el: unknown): el is Field =>
  el instanceof HTMLInputElement || el instanceof HTMLSelectElement || el instanceof HTMLTextAreaElement;
export const adminPasswordBounds = { minLength: 6, maxLength: 128 } as const;
export const adminPasswordHint =
  adminPasswordBounds.minLength + '–' + adminPasswordBounds.maxLength + ' символов';
export const UNC_EXAMPLE = String.raw`\\nas\club`;
export function uncRootError(raw: string): string {
  const value = raw.trim();
  if (!value) return 'Укажите сетевой путь к SMB-ресурсу.';
  if (!value.startsWith('\\\\')) return 'UNC-путь начинается с двух обратных слешей: ' + UNC_EXAMPLE;
  if (value.length > 260) return 'Путь должен содержать не более 260 символов.';
  const parts = value.slice(2).replace(/\\+$/, '').split('\\');
  if (parts.length !== 2)
    return 'Укажите только сервер и имя общей папки, без вложенных каталогов: ' + UNC_EXAMPLE;
  const [host, share] = parts;
  if (!/^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$/.test(host) || host.endsWith('.') || host.includes('..'))
    return 'Некорректное имя или IPv4-адрес NAS.';
  if (
    !share ||
    share.length > 255 ||
    share === '.' ||
    share === '..' ||
    share.endsWith('.') ||
    share.endsWith(' ') ||
    share.endsWith('$') ||
    /[<>:"/\\|?*\x00-\x1f\x7f]/.test(share) ||
    /^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)/i.test(share) ||
    share.toLowerCase() === '.f5-trash' ||
    share.toLowerCase().startsWith('.f5-upload-')
  )
    return 'Недопустимое имя общей папки. Административные ресурсы (C$, ADMIN$) не разрешены.';
  return '';
}
export function smbUserError(raw: string) {
  const value = raw.trim();
  if (!value) return 'Введите логин SMB.';
  if (
    raw.length > 256 ||
    /[\x00-\x1f\x7f]/.test(raw) ||
    value.startsWith('\\') ||
    value.endsWith('\\') ||
    value.split('\\').length > 2
  )
    return 'Введите имя пользователя или ДОМЕН\\пользователь (до 256 символов).';
  return '';
}
function fieldLabel(el: Field) {
  return (
    el.getAttribute('aria-label') || el.labels?.[0]?.textContent?.trim().slice(0, 100) || el.name || 'Поле'
  );
}
function message(el: Field) {
  const v = el.validity;
  if (v.customError) return el.validationMessage;
  if (v.valueMissing)
    return el instanceof HTMLInputElement && el.type === 'checkbox'
      ? 'Подтвердите действие.'
      : 'Заполните обязательное поле.';
  if (v.tooShort) return 'Минимум ' + el.getAttribute('minlength') + ' символов.';
  if (v.tooLong) return 'Максимум ' + el.getAttribute('maxlength') + ' символов.';
  if (v.rangeUnderflow) return 'Минимальное значение: ' + el.getAttribute('min') + '.';
  if (v.rangeOverflow) return 'Максимальное значение: ' + el.getAttribute('max') + '.';
  if (v.stepMismatch) return 'Допустимый шаг значения: ' + (el.getAttribute('step') || '1') + '.';
  if (v.badInput) return 'Введите число в допустимом формате.';
  if (v.typeMismatch)
    return el instanceof HTMLInputElement && el.type === 'email'
      ? 'Укажите корректный email.'
      : 'Укажите корректный адрес.';
  if (v.patternMismatch) return el.title || 'Формат значения не соответствует требованиям поля.';
  return 'Проверьте значение поля.';
}
// Native constraints still block submission. Capture invalid events across all
// React forms, including the initialization wizard, without copying field values.
export function FormValidationFeedback() {
  const [error, setError] = useState('');
  useEffect(() => {
    let first: Field | null = null;
    function clear() {
      if (first?.getAttribute('data-f5-invalid') === 'true') {
        first.removeAttribute('aria-invalid');
        first.removeAttribute('data-f5-invalid');
      }
      first = null;
      setError('');
    }
    function invalid(e: Event) {
      if (!isField(e.target)) return;
      const el = e.target;
      if (first && first.isConnected && first.form === el.form && first !== el && !first.validity.valid)
        return;
      clear();
      first = el;
      if (!el.hasAttribute('aria-invalid')) {
        el.setAttribute('aria-invalid', 'true');
        el.setAttribute('data-f5-invalid', 'true');
      }
      setError(fieldLabel(el) + ': ' + message(el));
    }
    function edit(e: Event) {
      if (isField(e.target)) clear();
    }
    document.addEventListener('invalid', invalid, true);
    document.addEventListener('input', edit, true);
    document.addEventListener('change', edit, true);
    document.addEventListener('submit', clear, true);
    window.addEventListener('hashchange', clear);
    window.addEventListener('f5:clear-validation', clear);
    return () => {
      document.removeEventListener('invalid', invalid, true);
      document.removeEventListener('input', edit, true);
      document.removeEventListener('change', edit, true);
      document.removeEventListener('submit', clear, true);
      window.removeEventListener('hashchange', clear);
      window.removeEventListener('f5:clear-validation', clear);
    };
  }, []);
  return error ? (
    <aside className="form-validation-feedback" role="alert">
      <CircleAlert className="validation-icon" size={20} aria-hidden="true" />
      <div><strong>Проверьте форму</strong><span>{error}</span></div>
      <button type="button" className="secondary" aria-label="Закрыть уведомление" onClick={() => setError('')}>
        <X size={16} aria-hidden="true" />
      </button>
    </aside>
  ) : null;
}
export function fieldError(form: HTMLFormElement, name: string, error: string) {
  const el = form.elements.namedItem(name);
  if (!isField(el) || !error) return false;
  el.setCustomValidity(error);
  el.reportValidity();
  return true;
}
export function clearCustomErrors(form: HTMLFormElement) {
  for (const el of Array.from(form.elements))
    if (isField(el) && el.validity.customError) el.setCustomValidity('');
}
