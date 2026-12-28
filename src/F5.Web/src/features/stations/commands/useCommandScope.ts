import { useLayoutEffect, useMemo } from 'react';
import { ApiError, type Session } from '../../../shared/api/api';
import type { useMutation } from '../../../shared/hooks/useMutation';

/** A return to identical inputs is a new review. Never reactivate an abandoned confirmation. */
export function useCommandScope(session: Session, key: string) {
  const scope = useMemo(() => ({ active: true }), [session, key]);
  useLayoutEffect(() => {
    scope.active = true;
    return () => { scope.active = false; };
  }, [scope]);
  return scope;
}

/** Keep the shared write lock and authentication handling, but only report feedback on the original form. */
export function useCommandAction(action: ReturnType<typeof useMutation>, session: Session, key: string) {
  const scope = useCommandScope(session, key);
  const { setError, setNotice } = action;
  useLayoutEffect(() => {
    setError('');
    setNotice('');
  }, [scope, setError, setNotice]);
  return {
    ...action,
    scope,
    async run(send: () => Promise<void>) {
      if (!scope.active) return;
      await action.run(async () => {
        try {
          await send();
        } catch (error) {
          if (scope.active || (error instanceof ApiError && error.status === 401)) throw error;
        }
      });
    },
  };
}
