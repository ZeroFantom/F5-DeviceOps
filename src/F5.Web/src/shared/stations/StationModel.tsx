import { memo } from 'react';

// The three visible faces share a local coordinate system. The camera stays
// above and to the left even at the ends of the hover transition.
export const StationModel = memo(function StationModel() {
  return (
    <span aria-hidden="true" className="station-model">
      <span className="case">
        <span className="case-side">
          <i className="case-cpu" />
          <i className="case-memory" />
          <i className="case-gpu" />
        </span>
        <span className="case-face">
          <i />
          <i />
          <i />
        </span>
        <span className="case-lid" />
      </span>
    </span>
  );
});
