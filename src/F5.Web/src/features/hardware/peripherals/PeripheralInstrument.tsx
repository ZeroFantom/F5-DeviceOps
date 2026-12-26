/** Original F5 line illustrations: decorative diagrams, never representations of measured data. */
export function PeripheralInstrument({kind}:{kind:'mouse'|'keyboard'|'wheel'}){
  return <svg className="care-instrument" viewBox="0 0 160 104" aria-hidden="true" focusable="false">
    <g className="care-art-guides" fill="none" strokeWidth="1">
      <path d="M12 14H148M12 90H148M10 22V82M150 22V82" strokeDasharray="3 5"/>
      <path d="M12 18v-5h5m126 0h5v5M12 86v5h5m126 0h5v-5"/>
    </g>
    {kind==='mouse'?<g className="care-art-body" fill="none" strokeWidth="2" strokeLinejoin="round">
      <path d="M80 10C51 10 38 29 38 58v10c0 18 16 28 42 28s42-10 42-28V58c0-29-13-48-42-48z"/>
      <path d="M80 11v38m-40 5h80M47 61v14m7-16v20M113 61v14m-7-16v20"/>
      <path className="care-art-accent" d="M70 26h20v18H70zM75 30v10m5-10v10m5-10v10"/>
      <path d="M70 81h20"/>
    </g>:kind==='keyboard'?<g className="care-art-body" fill="none" strokeWidth="1.8" strokeLinejoin="round">
      <rect x="18" y="24" width="124" height="57" rx="8"/>
      {[0,1,2].map(row=><g key={row}>{Array.from({length:10},(_,i)=><rect key={i} x={24+i*11.3} y={31+row*11.3} width="8.5" height="8" rx="1.4"/>)}</g>)}
      <rect x="25" y="66" width="15" height="8" rx="1.5"/><rect className="care-art-accent" x="43" y="66" width="61" height="8" rx="2"/><rect x="107" y="66" width="28" height="8" rx="1.5"/>
      <path d="M27 86h106"/>
    </g>:<g className="care-art-body" fill="none" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <rect x="65" y="19" width="30" height="66" rx="13"/>
      <path className="care-art-accent" d="M70 29h20M69 40h22M69 51h22M69 62h22M70 73h20"/>
      <path d="M43 32v40m-7-32 7-8 7 8M116 72V32m-7 32 7 8 7-8"/>
    </g>}
  </svg>;
}
