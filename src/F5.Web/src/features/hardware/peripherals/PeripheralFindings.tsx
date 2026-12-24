export const peripheralLabels: Record<string, string> = {
  'keyboard-input': 'Нажатия клавиатуры (частичная проверка)',
  'mouse-buttons': 'Кнопки мыши (частичная проверка)',
  'button-hold': 'Удержание выбранной кнопки',
  'wheel-up': 'Колесо вверх',
  'wheel-down': 'Колесо вниз',
  'pointer-movement': 'Движение курсора по углам',
  'audio-left': 'Левый аудиоканал',
  'audio-right': 'Правый аудиоканал',
};
export function PeripheralFindings({
  findings,
  note,
}: {
  findings?: { key: string; state: string; control?: string | null }[] | null;
  note?: string | null;
}) {
  if (!findings?.length) return null;
  const audio = (key: string) => key === 'audio-left' || key === 'audio-right';
  return (
    <div>
      {note && (
        <p className="command-help">
          <strong>Заключение администратора</strong>
          <span> · {note}</span>
        </p>
      )}
      <p>
        Результаты на момент теста.{' '}
        {findings.some((f) => audio(f.key))
          ? 'Для аудиоканалов показаны ответы о слышимости сигнала. Подключение наушников проверяется отдельно.'
          : 'Проверены только перечисленные функции.'}
      </p>
      {findings.map((f) => (
        <p key={f.key}>
          {peripheralLabels[f.key] || f.key}
          {f.control ? ' (' + f.control + ')' : ''} ·{' '}
          {audio(f.key)
            ? f.state === 'ok'
              ? 'Слышен нужный канал'
              : f.state === 'attention'
                ? 'Сигнал не слышен или звучит неверно'
                : 'Не проверено'
            : f.state === 'ok'
              ? 'Подтверждено'
              : f.state === 'attention'
                ? 'Требуется проверка'
                : 'Не подтверждено'}
        </p>
      ))}
      <details>
        <summary>JSON для автономного MCP-разбора</summary>
        <textarea
          aria-label="Обезличенные категории диагностики"
          readOnly
          rows={5}
          value={JSON.stringify({ findings: findings.map((f) => ({ key: f.key, state: f.state })) }, null, 2)}
        />
        <p>Передавайте только категории и статусы. Инструмент не подключается к ПК.</p>
      </details>
    </div>
  );
}
