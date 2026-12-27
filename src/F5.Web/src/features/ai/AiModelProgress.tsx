import { modelProgressView, type AiModelProgress as Progress } from './LocalAi';
import './ai-controls.css';

export function AiModelProgress({progress, at}: {progress?: Progress | null; at?: string | null}) {
  const view = modelProgressView(progress, at);
  if (!view) return null;
  return <div className="ai-model-progress">
    {view.percent != null && <>
      <div className="ai-model-progress-values"><strong>{view.percent}%</strong><small>{view.bytes}</small></div>
      <progress aria-label={view.label} value={view.percent} max={100}/>
    </>}
    <small>Этап: {view.time} · точное оставшееся время неизвестно</small>
  </div>;
}
