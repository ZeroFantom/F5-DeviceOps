import { memo } from 'react';

// Each workstation shares one vector drawing. Status and focus are supplied
// by the owning seat so the plan stays light on larger installations.
export const WorkstationArt = memo(function WorkstationArt() {
  return (
    <svg className="workstation-art" width="0" height="0" aria-hidden="true">
      <defs>
        <linearGradient id="desk-top" x2=".95" y2="1">
          <stop stopColor="#5c6e8d" />
          <stop offset=".48" stopColor="#36485e" />
          <stop offset="1" stopColor="#1c2c41" />
        </linearGradient>
        <linearGradient id="desk-case" x2=".4" y2="1">
          <stop stopColor="#30455b" />
          <stop offset="1" stopColor="#0d1524" />
        </linearGradient>
        <linearGradient id="desk-screen" x2=".8" y2="1">
          <stop stopColor="#435a78" />
          <stop offset=".45" stopColor="#203450" />
          <stop offset="1" stopColor="#0c1a32" />
        </linearGradient>
        <radialGradient id="desk-shadow">
          <stop stopColor="#000410" stopOpacity=".95" />
          <stop offset="1" stopColor="#000410" stopOpacity="0" />
        </radialGradient>
        <g id="desk-illustration">
          <ellipse cx="0" cy="21" rx="45" ry="13" fill="url(#desk-shadow)" />
          <path d="M-39 4v11l54 13V15M15 15v13l24-12V5" fill="#111b2b" stroke="#394a61" />
          <path d="M-39 2l26-11 53 11-25 14-54-12Z" fill="url(#desk-top)" stroke="#668097" strokeWidth=".8" />
          <path d="M-39 4l54 12 25-13" stroke="currentColor" strokeWidth="1.25" fill="none" />
          <path d="M-23 0l11-4L1-1l-9 5Z" fill="#11192a" stroke="#8495ae" strokeWidth=".5" />
          <path d="M-12 -11v11" stroke="#131d2b" strokeWidth="4" />
          <path d="M-11 -7v7" stroke="#8ba1b7" strokeWidth="1" />
          <path
            d="M-33 -29L9 -21V1L-33 -8Z"
            stroke="#8098b4"
            strokeLinejoin="round"
            fill="url(#desk-screen)"
          />
          <path d="M-32 -11Q-26 -21 -16 -15T8 -17V-1L-32 -9Z" fill="currentColor" opacity=".27" />
          <path d="M-32 -11Q-18 -9 -12 -15T8 -9V-1L-32 -9Z" fill="currentColor" opacity=".45" />
          <path d="M-32 -10Q-22 -15 -10 -10T8 -7" stroke="currentColor" strokeWidth="1.1" fill="none" />
          <path d="M14 -22l10-4 12 3-10 5Z" stroke="#8a9db2" strokeWidth=".7" fill="#596b84" />
          <path d="M14 -22v26l12 3v-25Z" stroke="#56647a" strokeWidth=".8" fill="url(#desk-case)" />
          <path d="M26 -18l10-5V2l-10 5Z" fill="#0b1323" stroke="#667b95" strokeWidth=".8" />
          <path d="M17 -15v8m3-7v8m3-7v8" stroke="currentColor" />
          {[-14, -7, 0].map((y) => (
            <g key={y} transform={'translate(31 ' + y + ') skewY(-21)'} fill="none" stroke="currentColor">
              <circle r="2.9" strokeWidth=".9" />
              <circle r="1" strokeWidth="1.2" />
            </g>
          ))}
          <path d="M-23 5l7-3L4 6l-7 4Z" fill="#0c1323" stroke="#748ba6" strokeWidth=".6" />
          <path d="M-18 4l17 3.2m-19-2 17 3.4" stroke="currentColor" opacity=".8" strokeDasharray="1.5 .75" />
          <ellipse cx="9" cy="9" rx="3" ry="1.7" fill="#0f1827" stroke="#8f9dbd" strokeWidth=".7" />
        </g>
      </defs>
    </svg>
  );
});
