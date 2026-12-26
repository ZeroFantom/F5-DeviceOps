import { ActionDialog } from './shared/ui/ActionDialog';
import { ChartProvider } from './shared/charts/ChartMode';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';
import { InitializationWizard } from './features/setup/InitializationWizard';
import { FormValidationFeedback } from './shared/ui/FormValidation';
import './app/styles/style.css';
import './app/styles/components.css';
import './app/workspace/workspace.css';
import './app/styles/surfaces.css';
import './features/analytics/analytics.css';
import './features/diagnostics/incidents.css';
import './features/stations/station-maintenance.css';
import './features/stations/fleet/fleet-refinements.css';
import './features/diagnostics/operation-status.css';
import './features/stations/simple-mode.css';
import './features/desktop/desktop-workspace.css';
import './app/workspace/workspace-layouts.css';
import './features/stations/fleet/fleet-surface.css';
import './app/styles/product-polish.css';
import './shared/ui/record-layout.css';
import './features/stations/fleet/fleet-instrument.css';
import './features/stations/fleet/fleet-art-direction.css';
import './app/styles/table-grammar.css';

// Setup is isolated from ordinary session restoration until initialization is complete.
const mount = document.getElementById('root');
if (!mount) throw Error('Missing React root');
createRoot(mount).render(
  <>
    {location.pathname === '/setup' ? (
      <InitializationWizard onComplete={() => location.replace('/')} />
    ) : (
      <ChartProvider>
        <App />
      </ChartProvider>
    )}
    <ActionDialog />
    <FormValidationFeedback />
  </>,
);
