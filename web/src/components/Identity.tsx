const paths = {
  projects: "M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z",
  reports: "M6 3h8l5 5v13H5V3z M14 3v6h5 M9 13h6 M9 17h4",
  flats: "M3 21h18 M5 21V4h10v17 M15 10h5v11 M9 8h2 M9 12h2 M9 16h2",
  schedule: "M3 5h18v16H3z M7 3v4 M17 3v4 M3 10h18 M7 14h3 M14 14h3 M7 17h3",
  audit: "M3 11a9 9 0 1 1 2 7 M3 5v6h6 M12 7v6l4 2",
  drafts: "M4 17 17 4l3 3L7 20H4z M14 7l3 3",
  late: "M12 3 2 21h20z M12 10v4 M12 17v.3",
  setup: "M3 7h4m4 0h10 M3 17h10m4 0h4 M7 4h4v6H7z M13 14h4v6h-4z",
  search: "M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0 M15 15l6 6",
  arrow: "M5 12h14m-6-6 6 6-6 6",
  logout: "M10 4H4v16h6m-1-8h12m-5-5 5 5-5 5",
  plus: "M4 12h16M12 4v16",
};
export function Icon({name}: {name: keyof typeof paths}) {
  return <svg className="icon" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" strokeLinecap="round" aria-hidden="true"><path d={paths[name]}/></svg>;
}
export function Brand() {
  return <><svg width="32" height="34" viewBox="0 0 32 34" aria-hidden="true">
    <path fill="#588dff" d="M1 9 16 1l15 8-6 3-9-5-9 5v10l9 5 9-5v-3l-9 5-6-3 21-11v15l-15 8-15-8z"/>
    <path fill="#a7e4ff" d="M10 14 16 11l6 3-6 4z"/>
  </svg>Charts-PRO <span>Inspection</span></>;
}

// Axonometric floor plates and facade mullions for the workspace header.
export function Skyline() {
  const towers = [[100,99,61,5],[225,61,71,8],[324,110,56,5],[435,34,78,11],[538,82,58,7]];
  return <svg className="skyline" viewBox="0 0 620 200" fill="none" aria-hidden="true">
    <g stroke="currentColor" strokeWidth=".65">
      {Array.from({length:29},(_,i)=><path key={i} opacity=".35" d={`M${i*32-220} 200l460-200 M${i*32-220} 0l460 200`}/>)}
      {towers.map(([x,y,w,n])=><g key={x} transform={`translate(${x} ${y})`}>
        <path fill="var(--tower)" d={`M-${w} 0 0 -${w*.42} ${w} 0v180h-${w*2}z`}/>
        <path fill="currentColor" opacity=".17" d={`M0 ${w*.42} ${w} 0v180H0z`}/>
        {Array.from({length:n+2},(_,i)=><path key={i} d={`M-${w} ${i*15}l${w} ${w*.42} ${w} -${w*.42}v3l-${w} ${w*.42} -${w} -${w*.42}z`}/>)}
        {Array.from({length:17},(_,i)=><path key={i} d={`M${(i-8)*w/8} ${(8-Math.abs(i-8))*w*.42/8}v180`}/>)}
        <path d={`M-${w*.62} 0 0 -${w*.26} ${w*.62} 0 0 ${w*.26}z`}/>
      </g>)}
    </g>
  </svg>;
}
