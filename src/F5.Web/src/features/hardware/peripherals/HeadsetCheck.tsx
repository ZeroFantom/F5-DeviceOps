import { useState } from 'react';
import { Headphones, Mic } from 'lucide-react';
import { audioIdentity, audioVerdict, availableAudio, type AudioCheck, type Verdict } from '../readings';
import { recentObservation, type Observation, type Presence } from './PeripheralPresencePanel';

const empty: AudioCheck = { id: '', verdict: '' };

function ManualCheck({ presence }: { presence: Presence }) {
  const [output, setOutput] = useState(empty);
  const [input, setInput] = useState(empty);
  const endpoints = availableAudio(presence);
  const result = audioVerdict(presence, output, input);
  if (endpoints.length < 2)
    return <p role="status">Windows пока не подтвердила два активных аудиоустройства. Проверьте подключение и обновите опись.</p>;

  function row(microphone: boolean) {
    const Icon = microphone ? Mic : Headphones;
    const title = microphone ? 'Вход' : 'Выход';
    const value = microphone ? input : output;
    const other = microphone ? output : input;
    const update = microphone ? setInput : setOutput;
    return (
      <div className="headset-row">
        <label>
          <span><Icon size={16} aria-hidden />{title} Windows</span>
          <select value={value.id} onChange={(e) => update({ id: e.target.value, verdict: '' })}>
            <option value="">Сверьте с выбором на ПК</option>
            {endpoints.map((d) => (
              <option key={d.instance} value={d.instance} disabled={d.instance === other.id}>
                {d.name} · {d.instance.slice(0, 8)}
              </option>
            ))}
          </select>
        </label>
        <label>
          {microphone ? 'Скажите пару слов' : 'Включите тестовый звук'}
          <select value={value.verdict} disabled={!value.id}
            onChange={(e) => update({ ...value, verdict: e.target.value as Verdict })}>
            <option value="">Не проверено</option>
            <option value="pass">{microphone ? 'Индикатор реагирует' : 'Звук слышен'}</option>
            <option value="fail">{microphone ? 'Нет реакции' : 'Звука нет'}</option>
          </select>
        </label>
      </div>
    );
  }
  return (
    <>
      {row(false)}
      {row(true)}
      <div className="headset-outcome">
        <span role="status" data-result={result}>
          {result === 'pass' ? 'Оператор подтвердил звук и реакцию микрофона.' :
            output.verdict === 'fail' || input.verdict === 'fail'
            ? 'Проверьте выбор устройств, Mute и кабель. Повторите проверку.' :
            'Для подтверждения проверьте оба направления.'}
        </span>
        <button type="button" className="subtle" disabled={!input.id && !output.id}
          onClick={() => {setOutput(empty); setInput(empty);}}>Сбросить</button>
      </div>
    </>
  );
}

/** Local, operator-only results. No sound capture, default-device changes or persistent status. */
export function HeadsetCheck({ observation, online }: { observation: Observation; online: boolean }) {
  const p = observation.data;
  return (
    <details className="headset-check">
      <summary>Проверить гарнитуру после замены</summary>
      <p>На самом ПК откройте «Параметры → Система → Звук». Сверьте выход и вход одной гарнитуры.
        Если устройства неразличимы, оставьте проверку незавершённой.</p>
      {!online || !p || !recentObservation(observation)
        ? <p role="status">Ждём свежую опись подключённого ПК.</p>
        : <ManualCheck key={audioIdentity(p)} presence={p} />}
      <small>F5 не записывает звук. Выбор и результаты видны только здесь до смены устройств или ухода со страницы.</small>
    </details>
  );
}
