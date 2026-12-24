import { writeAdmin, type Session } from '../../../shared/api/api.ts';
import { limits } from '../../../config/runtime.ts';
import type { BatchResult } from '../types';

/** Explicit operator choices. A confirmation left out by a screen must never be inferred by the transport. */
export interface BatchCommand {
  agentIds: readonly string[];
  kind: string;
  color?: string | null;
  browserChanges?: readonly { key: string; state: string }[];
  confirmRestart?: boolean;
  urgentRestart?: boolean;
  silentRestart?: boolean;
  restartReason?: string | null;
  confirmNetwork?: boolean;
  confirmServicing?: boolean;
  confirmInstallation?: boolean;
  confirmGHubBeforeMouse?: boolean;
  confirmNvidiaAppTerms?: boolean;
  confirmNvidiaBundle?: boolean;
  waitForDesktop?: boolean;
}

/**
 * Each selected PC must have one matching result, even if the server refuses its job.
 * Never retry a partial write automatically. An accepted operation may already be running.
 */
export async function submitBatch(session: Session, command: BatchCommand): Promise<BatchResult[]> {
  const targets = new Set(command.agentIds);
  if (!targets.size || targets.size > limits.stationBatch || targets.size !== command.agentIds.length) {
    throw new Error('Проверьте количество ПК и повторяющиеся станции.');
  }
  const rows = await writeAdmin<BatchResult[]>('/jobs/batch', session, command);
  if (
    !Array.isArray(rows) ||
    rows.length !== targets.size ||
    rows.some((row) => !row || typeof row.status !== 'string' || !targets.delete(row.id))
  ) {
    throw new Error('Ответ неполный. Проверьте историю заданий перед повтором.');
  }
  return rows;
}
