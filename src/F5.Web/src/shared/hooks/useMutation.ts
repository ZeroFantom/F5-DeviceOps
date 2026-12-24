import { useRef, useState } from 'react';
import { ApiError, messageOf } from '../api/api';
import type { PageProps } from './useResource';

/** Serialize explicit writes within one form, including repeated clicks before React commits busy state. */
export function useMutation({ onExpire }: PageProps) {
  const lock = useRef(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  async function run(action: () => Promise<void>) {
    if (lock.current) return;
    lock.current = true;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) onExpire();
      else setError(messageOf(error));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }

  return { busy, error, notice, setError, setNotice, run };
}
