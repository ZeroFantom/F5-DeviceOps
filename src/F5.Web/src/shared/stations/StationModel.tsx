import { memo } from 'react';

// Original F5 equipment glyph. Fixed viewBox, no perspective transform or
// external assets: the same silhouette remains readable at compact row sizes.
export const StationModel = memo(function StationModel() {
  return (
    <span aria-hidden="true" className="station-model">
      <svg viewBox="0 0 64 64" className="station-model-vector" fill="none">
        <path d="M5 10h38v29H5z" fill="#141724" stroke="#9daac7" strokeWidth="1.7" strokeLinejoin="round"/>
        <path d="M8 13h32v22H8z" fill="#26324a"/>
        <path d="M9 34 31 13h8L19 34z" fill="#899bda" opacity=".25"/>
        <path d="M12 17h10" stroke="var(--light)" strokeWidth="1.5" strokeLinecap="round"/>
        <path d="M24 39v9m-10 0h20" stroke="#8a94b0" strokeWidth="2" strokeLinecap="round"/>
        <rect x="46" y="12" width="13" height="38" rx="3" fill="#22263b" stroke="#99a6c5" strokeWidth="1.5"/>
        <path d="M49 17h7m-7 4h7m-7 4h7" stroke="#9baacb" strokeLinecap="round"/>
        <circle cx="52.5" cy="33" r="3.3" stroke="var(--light)" strokeWidth="1.5"/>
        <path d="M52.5 43v2" stroke="var(--light)" strokeWidth="2" strokeLinecap="round"/>
        <path d="M8 54h50" stroke="#6e7c9a" strokeWidth="1.5" strokeLinecap="round"/>
      </svg>
    </span>
  );
});
