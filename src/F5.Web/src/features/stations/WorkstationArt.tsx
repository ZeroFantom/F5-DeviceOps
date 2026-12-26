import { memo } from 'react';

// Shared original vector desk tile for the floor plan. Status belongs to
// its surrounding seat marker; no invented device telemetry is drawn.
export const WorkstationArt = memo(function WorkstationArt() {
  return (
    <svg className="workstation-art" width="0" height="0" aria-hidden="true">
      <defs>
        <g id="desk-illustration">
          <rect x="-35" y="-25" width="70" height="53" rx="8" fill="#172632" stroke="#4a687d" strokeWidth="1.2"/>
          <path d="M-31 18h62" stroke="#49536d"/>
          <rect x="-30" y="-18" width="48" height="28" rx="2" fill="#101b28" stroke="#a2c2d1" strokeWidth="1.2"/>
          <path d="M-28 -16h44v24h-44z" fill="#263750"/>
          <path d="M-27 7 0-16h10L-14 7z" fill="#8195c6" opacity=".24"/>
          <path d="M-21 -10h11" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round"/>
          <path d="M-6 10v6m-10 0H4" stroke="#8a94b0" strokeWidth="1.3" strokeLinecap="round"/>
          <rect x="22" y="-15" width="8" height="27" rx="2" fill="#141c2b" stroke="#7b88a3"/>
          <path d="M24 -10h4m-4 4h4" stroke="#62708e" strokeLinecap="round"/>
          <circle cx="26" cy="5" r="2" fill="currentColor" stroke="none"/>
          <rect x="-19" y="19" width="24" height="5" rx="2" fill="#111724" stroke="#7886a0" strokeWidth=".7"/>
          <path d="M-16 21.5H2" stroke="#8492b0" strokeDasharray="1 1"/>
          <rect x="11" y="19" width="6" height="6" rx="3" fill="#111724" stroke="#7886a0" strokeWidth=".7"/>
        </g>
      </defs>
    </svg>
  );
});
