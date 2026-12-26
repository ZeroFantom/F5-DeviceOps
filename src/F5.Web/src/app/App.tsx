import { useEffect, useState } from 'react';
import { PanelsTopLeft, LogOut } from 'lucide-react';
import { PanelMenu } from '../shared/ui/PanelMenu';
import { SectionSearch } from './navigation/SectionSearch';
import { pages, sections } from './navigation/pages';
import {
  groups,
  getRoute,
  parentOf,
  titleOf,
  SectionTabs,
  TaskDirectory,
  isFleetRoute,
} from './navigation/Navigation';
import { StationsPanel } from '../features/stations/StationsPanel';
import { DownloadAlertsProvider, DownloadNotice } from '../features/policies/downloads/DownloadAlerts';
import { RealtimeProvider, RealtimeStatus } from '../shared/realtime/Realtime';
import { WorkspaceContext, WorkspacePicker, usePreferences } from './workspace/Workspace';
import { FullscreenSwitch } from './workspace/FullscreenSwitch';
import { Login } from './auth/Login';
import { useSession } from './auth/useSession';
import { Sidebar } from './navigation/Sidebar';
import { Brand } from './Brand';
import { descriptionFor } from './navigation/routeCatalog.ts';
import { HelpDialog } from '../features/help/HelpDialog';

/** Preserve fleet state across station tabs, and reset page-local state when changing sections. */
export function App() {
  const [currentRoute, setRoute] = useState(getRoute),
    [open, setOpen] = useState(false);
  const { session, loading, error, signout, expire, accept } = useSession();
  const prefs = usePreferences(session),
    simple = prefs.data.simple;
  const route = simple ? 'stations' : currentRoute;
  function changeWorkspace() {
    location.hash = 'stations';
    prefs.update({ simple: !simple });
    setOpen(false);
  }
  useEffect(() => {
    const change = () => setRoute(getRoute());
    window.addEventListener('hashchange', change);
    return () => window.removeEventListener('hashchange', change);
  }, []);
  const parent = parentOf(route),
    page = isFleetRoute(route) ? StationsPanel : pages[route],
    group = groups.find(([, items]) => items.some((r) => r[0] === parent))?.[0],
    title = titleOf(route);
  useEffect(() => {
    document.title = title + ' · F5 DeviceOps';
    window.scrollTo(0, 0);
    setOpen(false);
  }, [route, title]);
  if (loading || !session)
    return (
      <div className="auth-shell">
        <div className="auth-brand">
          <Brand />
          <span>Локальное управление инфраструктурой клуба</span>
          <div className="auth-identity" aria-hidden="true">
            <div className="auth-signal"><i/><i/><i/><i/><i/></div>
            <strong>Инфраструктура<br/>под контролем</strong>
            <small>СТАНЦИИ / СЕТЬ / ДИАГНОСТИКА</small>
          </div>
        </div>
        <main className="auth-main">
          {error && (
            <p role="alert" className="feedback error">
              {error}
            </p>
          )}
          {loading ? (
            <div className="login" role="status">
              Проверка сессии…
            </div>
          ) : (
            <Login onLogin={accept} />
          )}
          <p className="auth-note">Данные и настройки остаются на сервере клуба.</p>
        </main>
      </div>
    );
  const Page = page;
  return (
    <WorkspaceContext.Provider value={prefs}>
      <RealtimeProvider session={session}>
        <DownloadAlertsProvider session={session} onExpire={expire}>
          <div data-layout={prefs.layout} className={simple ? 'shell simple-shell' : 'shell'}>
            <a
              href="#main-content"
              className="skip-link"
              onClick={(e) => {
                e.preventDefault();
                document.getElementById('main-content')?.focus();
              }}
            >
              К содержимому
            </a>
            {!simple && <Sidebar route={parent} open={open} setOpen={setOpen} />}
            <main id="main-content" tabIndex={-1}>
              <header className="page-header">
                {simple && (
                  <span className="simple-logo" aria-hidden>
                    F5
                  </span>
                )}
                <div className="page-title">
                  <div className="eyebrow">
                    <span>{simple ? 'F5 DeviceOps · Local' : group}</span>
                  </div>
                  <h1>{simple ? 'Управление станциями' : title}</h1>
                  {!simple && <p>{descriptionFor(route)}</p>}
                </div>
                <div className="header-actions">
                  {simple ? (
                    <FullscreenSwitch />
                  ) : (
                    <SectionSearch sections={sections} onNavigate={() => setOpen(false)} />
                  )}
                  <HelpDialog simple={simple} onNavigate={() => setOpen(false)} />
                  <WorkspacePicker />
                  <button
                    type="button"
                    className="secondary mode-toggle"
                    onClick={changeWorkspace}
                    aria-label={simple ? 'Полная панель' : 'Простой режим'}
                    title={simple ? 'Полная панель' : 'Простой режим'}
                  >
                    <PanelsTopLeft size={16} aria-hidden />
                    <span className="mode-toggle-label">{simple ? 'Расширенный' : 'Простой режим'}</span>
                  </button>
                  <PanelMenu
                    account
                    label="Меню профиля"
                    trigger={
                      <>
                        <span className="avatar">
                          {(session.name || 'А').slice(0, 1).toUpperCase()}
                          <RealtimeStatus />
                        </span>
                      </>
                    }
                  >
                    <strong>{session.name || 'Администратор'}</strong>
                    {!simple && session.accountId && <a href="#staff?tab=profile">Мой профиль</a>}
                    <button type="button" onClick={signout}>
                      <LogOut size={15} aria-hidden />
                      Выйти
                    </button>
                  </PanelMenu>
                </div>
              </header>
              <DownloadNotice />
              {prefs.state === 'failed' && (
                <div role="alert" className="fleet-warning">
                  Оформление изменено только на этой странице. Не удалось сохранить профиль.
                  <button className="secondary" onClick={() => prefs.update({})}>
                    Повторить
                  </button>
                </div>
              )}
              {error && (
                <p className="feedback error" role="alert">
                  {error}
                </p>
              )}
              <div className="page-content" key={isFleetRoute(route) ? 'fleet' : parent}>
                <SectionTabs route={route}>
                  {simple ? (
                    <StationsPanel simple session={session} onExpire={expire} />
                  ) : route === 'admin' ? (
                    <TaskDirectory id="admin" />
                  ) : (
                    Page && <Page session={session} onExpire={expire} />
                  )}
                </SectionTabs>
              </div>
            </main>
          </div>
        </DownloadAlertsProvider>
      </RealtimeProvider>
    </WorkspaceContext.Provider>
  );
}
