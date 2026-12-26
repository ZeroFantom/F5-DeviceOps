import { memo } from 'react';

// Shared original vector desk tile for the floor plan. Status belongs to
// its surrounding seat marker; no invented device telemetry is drawn.
export const WorkstationArt = memo(function WorkstationArt() {
  return (
    <svg className="workstation-art" width="0" height="0" aria-hidden="true">
      <defs>
        <g id="desk-illustration">
          <rect x="-35" y="-25" width="70" height="53" rx="9" fill="#202738" stroke="#52617b" strokeWidth="1.2"/>
          <path d="M-31 16h62" stroke="#49536d"/>
          <rect x="-28" y="-18" width="43" height="29" rx="3" fill="#101725" stroke="#8491ac" strokeWidth="1.2"/>
          <path d="M-25 -14h37v21h-37z" fill="#263750"/>
          <path d="M-24 6 0-14h8L-11 6z" fill="#8195c6" opacity=".24"/>
          <path d="M-21 -10h11" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round"/>
          <path d="M-7 11v5m-9 0H2" stroke="#8a94b0" strokeWidth="1.3" strokeLinecap="round"/>
          <rect x="19" y="-18" width="10" height="30" rx="2" fill="#141c2b" stroke="#7b88a3"/>
          <path d="M22 -13h4m-4 4h4m-4 4h4" stroke="#62708e" strokeLinecap="round"/>
          <circle cx="24" cy="5" r="2" fill="currentColor" stroke="none"/>
          <rect x="-19" y="19" width="24" height="5" rx="2" fill="#111724" stroke="#7886a0" strokeWidth=".7"/>
          <path d="M-16 21.5H2" stroke="#8492b0" strokeDasharray="1 1"/>
          <rect x="11" y="19" width="6" height="6" rx="3" fill="#111724" stroke="#7886a0" strokeWidth=".7"/>
        </g>
      </defs>
    </svg>
  );
});
