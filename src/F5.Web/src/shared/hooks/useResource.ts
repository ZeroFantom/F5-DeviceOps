import { useEffect, useState } from 'react';
import { ApiError, messageOf, readAdmin, type Session } from '../api/api';
import { useRealtime } from '../realtime/Realtime';
import { fleetPath, resourcePolicy } from '../realtime/resourcePolicy';
import { timing } from '../../config/runtime';

export interface PageProps {
  session: Session;
  onExpire: () => void;
}

interface Snapshot<T> {
  path: string;
  session: Session;
  data: T;
}

/**
 * Read a session-scoped resource and coalesce concurrent invalidations.
 * Explicit refreshes cancel unfinished reads. Inactive tabs stop polling.
 */
export function useResource<T>(path: string | null, { session, onExpire }: PageProps, interval = 0) {
  const { subscribe } = useRealtime();
  const [result, setResult] = useState<Snapshot<T> | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [epoch, setEpoch] = useState(0);

  useEffect(() => {
    setError('');
    if (!path) {
      setResult(null);
      setLoading(false);
      return;
    }
    const key = path;
    const controller = new AbortController();
    const policy = resourcePolicy(key);
    const { signal } = controller;
    let pending = false;
    let dirty = false;
    let last = 0;
    let delayed: number | undefined;
    setResult((old) => (old?.path === key && old.session === session ? old : null));
    setLoading(true);

    async function load() {
      if (pending || signal.aborted) return;
      pending = true;
      last = Date.now();
      try {
        const data = await readAdmin<T>(key, session, signal);
        if (!signal.aborted) {
          setResult({ path: key, session, data });
          setError('');
        }
      } catch (error) {
        if (signal.aborted) return;
        if (error instanceof ApiError && error.status === 401) onExpire();
        else setError(messageOf(error));
      } finally {
        pending = false;
        if (!signal.aborted) {
          setLoading(false);
          if (dirty) {
            dirty = false;
            schedule();
          }
        }
      }
    }

    function schedule() {
      if (signal.aborted || document.hidden) return;
      if (pending) {
        dirty = true;
        return;
      }
      if (delayed !== undefined) return;
      const wait = Math.max(0, policy.throttle - (Date.now() - last));
      delayed = window.setTimeout(() => {
        delayed = undefined;
        if (!document.hidden) void load();
      }, wait);
    }

    const unsubscribe = subscribe((hint) => {
      if (policy.matches(hint)) schedule();
    });
    document.addEventListener('visibilitychange', schedule);
    void load();
    const timer =
      interval > 0
        ? window.setInterval(() => {
            if (!document.hidden && delayed === undefined) void load();
          }, interval)
        : undefined;
    return () => {
      controller.abort();
      unsubscribe();
      document.removeEventListener('visibilitychange', schedule);
      window.clearTimeout(delayed);
      window.clearInterval(timer);
    };
  }, [path, session, onExpire, epoch, interval, subscribe]);

  const data = result?.path === path && result.session === session ? result.data : null;
  return { data, error, loading, refresh: () => setEpoch((value) => value + 1) };
}

/** Read the fleet using the smallest station projection required by the screen. */
export function useFleet<T>(props: PageProps, interval: number = timing.poll.fleet) {
  return useResource<T[]>(fleetPath, props, interval);
}
