import { SelectField } from './WorkspaceUi';

export function Pagination({
  total,
  page,
  size,
  onPage,
  onSize,
  label = 'Страницы',
  sizes = [12, 24, 48],
  disabled = false,
}: {
  sizes?: number[];
  disabled?: boolean;
  total: number;
  page: number;
  size: number;
  onPage: (p: number) => void;
  onSize?: (n: number) => void;
  label?: string;
}) {
  const pages = Math.max(1, Math.ceil(total / size)),
    current = Math.min(page, pages - 1);
  return (
    <div className="pagination" role="group" aria-label={label} aria-busy={disabled}>
      <span>
        {total ? current * size + 1 : 0}–{Math.min(total, (current + 1) * size)} из {total}
      </span>
      <div className="pagination-buttons">
        <button
          type="button"
          className="secondary"
          aria-label="Предыдущая страница"
          disabled={disabled || current === 0}
          onClick={() => onPage(current - 1)}
        >
          ‹
        </button>
        <strong>
          {current + 1} / {pages}
        </strong>
        <button
          type="button"
          className="secondary"
          aria-label="Следующая страница"
          disabled={disabled || current + 1 >= pages}
          onClick={() => onPage(current + 1)}
        >
          ›
        </button>
      </div>
      {onSize && (
        <SelectField
          label="Количество на странице"
          value={String(size)}
          disabled={disabled}
          onChange={(v) => onSize(Number(v))}
          options={sizes.map((n) => ({ value: String(n), label: String(n) }))}
        />
      )}
    </div>
  );
}
