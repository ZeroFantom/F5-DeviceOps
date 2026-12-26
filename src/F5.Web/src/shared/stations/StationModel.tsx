import { memo } from 'react';

// Original F5 equipment glyph. Fixed viewBox, no perspective transform or
// external assets: the same silhouette remains readable at compact row sizes.
export const StationModel = memo(function StationModel() {
  return (
    <span aria-hidden="true" className="station-model">
      <svg viewBox="0 0 64 64" className="station-model-vector" fill="none">
        <path d="M3 11h43v27H3z" fill="#141724" stroke="#9daac7" strokeWidth="1.7" strokeLinejoin="round"/>
        <path d="M5 13h39v23H5z" fill="#26324a"/>
        <path d="M6 35 31 13h10L17 35z" fill="#899bda" opacity=".25"/>
        <path d="M12 17h10" stroke="var(--light)" strokeWidth="1.5" strokeLinecap="round"/>
        <path d="M24.5 38v8m-11 0h22" stroke="#8a94b0" strokeWidth="2" strokeLinecap="round"/>
        <rect x="49" y="15" width="11" height="33" rx="3" fill="#22263b" stroke="#99a6c5" strokeWidth="1.5"/>
        <path d="M52 20h5m-5 4h5" stroke="#9baacb" strokeLinecap="round"/>
        <circle cx="54.5" cy="31" r="2.7" stroke="var(--light)" strokeWidth="1.5"/>
        <path d="M54.5 41v2" stroke="var(--light)" strokeWidth="2" strokeLinecap="round"/>
        <path d="M5 50h54" stroke="#6e7c9a" strokeWidth="1.5" strokeLinecap="round"/>
      </svg>
    </span>
  );
});
