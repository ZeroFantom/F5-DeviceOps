import { useState, useEffect, useCallback } from 'react';
import { ApiError, restore, logout, messageOf, type Session } from '../../shared/api/api';

/** Own the initial restore, manual sign-out and expiry lifecycle outside page components. */
export function useSession() {
  const [session, setSession] = useState<Session | null>(null),
    [loading, setLoading] = useState(true),
    [error, setError] = useState('');
  const accept = (s: Session) => {
    setError('');
    setSession(s);
  };
  const expire = useCallback(() => {
    setSession(null);
    setError('Сессия истекла. Войдите снова.');
  }, []);
  useEffect(() => {
    const c = new AbortController();
    restore(c.signal)
      .then((s) => {
        if (!c.signal.aborted) setSession(s);
      })
      .catch((e) => {
        if (!c.signal.aborted) setError(messageOf(e));
      })
      .finally(() => {
        if (!c.signal.aborted) setLoading(false);
      });
    return () => c.abort();
  }, []);
  useEffect(() => {
    if (!session?.expiresAt) return;
    const t = setTimeout(expire, Math.max(0, Date.parse(session.expiresAt) - Date.now()));
    return () => clearTimeout(t);
  }, [session, expire]);
  async function signout() {
    if (!session) return;
    try {
      await logout(session);
      setSession(null);
      setError('');
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) expire();
      else setError('Выход не подтверждён: ' + messageOf(e));
    }
  }
  return { session, loading, error, signout, expire, accept };
}
