import { createContext, useContext, useEffect, useMemo, useState } from 'react';
import type { ReactNode } from 'react';
import type { Session } from '../api/api';

import type { Listener } from './protocol';
import { RealtimeConnection } from './connection';

interface Bus {
  subscribe: (fn: Listener) => () => void;
  connected: boolean;
}
const Context = createContext<Bus>({ subscribe: () => () => {}, connected: false });

/** Connect once at the authenticated root. Screens subscribe to hints without opening their own sockets. */
export function RealtimeProvider({ session, children }: { session: Session | null; children: ReactNode }) {
  const [connected, setConnected] = useState(false),
    listeners = useMemo(() => new Set<Listener>(), []);
  const subscribe = useMemo(
    () => (fn: Listener) => {
      listeners.add(fn);
      return () => {
        listeners.delete(fn);
      };
    },
    [listeners],
  );
  useEffect(() => {
    setConnected(false);
    if (!session) return;
    let disposed = false;
    const connection = new RealtimeConnection(
      session.token,
      (hint) => {
        if (!disposed) for (const fn of [...listeners]) fn(hint);
      },
      (ready) => {
        if (!disposed) setConnected(ready);
      },
    );
    return () => {
      disposed = true;
      connection.stop();
    };
  }, [session, listeners]);
  const value = useMemo(() => ({ subscribe, connected }), [subscribe, connected]);
  return <Context.Provider value={value}>{children}</Context.Provider>;
}
export const useRealtime = () => useContext(Context);
export function RealtimeStatus() {
  const { connected } = useRealtime();
  return (
    <span
      className={'transport-status ' + (connected ? 'online' : 'muted')}
      role="status"
      title={connected ? 'Сервер на связи' : 'Переподключение к серверу'}
    >
      {connected ? 'SignalR · в сети' : 'HTTP · резервный режим'}
    </span>
  );
}
