import { memo } from 'react';

// Shared original vector desk tile for the floor plan. Status belongs to
// its surrounding seat marker; no invented device telemetry is drawn.
export const WorkstationArt = memo(function WorkstationArt() {
  return (
    <svg className="workstation-art" width="0" height="0" aria-hidden="true">
      <defs>
        <g id="desk-illustration">
          <rect x="-35" y="-25" width="70" height="53" rx="8" fill="#172632" stroke="#4a687d" strokeWidth="1.2"/>
          <rect x="-30" y="-17" width="49" height="29" rx="1.6" fill="#0c1420" stroke="#8cabbc" strokeWidth=".9"/>
          <rect x="-28.5" y="-15.5" width="46" height="25" rx=".5" fill="#234054"/>
          <path d="M-28 9 2-15.5h15.5V9z" fill="#78a6bb" opacity=".1"/>
          <circle cx="15" cy="10.8" r=".65" fill="currentColor"/>
          <path d="M-5.5 12v5m-8 0h16" stroke="#8199a9" strokeWidth="1.05" strokeLinecap="round"/>
          <rect x="23" y="-14" width="8" height="30" rx="1.6" fill="#111c27" stroke="#7291a5" strokeWidth=".9"/>
          <path d="M25 -9v19" stroke="#405c70" strokeWidth=".8" strokeLinecap="round"/>
          <circle cx="28" cy="-10" r=".9" fill="currentColor"/>
        </g>
      </defs>
    </svg>
  );
});
