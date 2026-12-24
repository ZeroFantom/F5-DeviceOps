import { memo } from 'react';
import { Check } from 'lucide-react';
import { gameLabel } from './GameLabels';
import './room-cards.css';

type Game = 'cs2' | 'minecraft' | 'dota2';

function Dusk() {
  return (
    <>
      <circle cx="142" cy="50" r="44" fill="#ffb143" opacity=".14" />
      <circle cx="142" cy="50" r="33" fill="#ffc375" opacity=".24" />
      <circle cx="142" cy="50" r="26" fill="#ffe1a0" />
      <path d="M56 77l42-35 22 17 20-6 10 5 28-14 40 14v56H50z" fill="#cb7951" />
      <path d="M92 68h24V51h10v-6h10v14h18v-8h16V38h10v9h23v50H92z" fill="#ac5541" />
      <path d="M101 26l2 5 6-1-6 3zM82 34l5 4 6-3-7 6zM114 17l4 4 5-2-6 4z" fill="#633342" />
      <path d="M61 133V80l33-6V52l18-3v26l18-2v60z" fill="#93483d" />
      <path d="M108 50l10 4v17h14v-7l37 3v18h19v50h-80z" fill="#50303a" />
      <path d="M103 78l49-7v56h-49z" fill="#f3a761" />
      <path d="M117 126V99c0-15 22-18 22-4v31" fill="#874040" />
      <path d="M122 126v-25c0-14 17-17 17-5v30" fill="#392436" />
      <path d="M105 80l51-7-2 5-49 6z" fill="#ad5a40" />
      <path d="M156 73l20 7v50h-20z" fill="#70313a" />
      <path d="M148 74V48l9-4v-9h16v7l8 3v35z" fill="#9e4838" />
      <path d="M151 64V37l23-5v30z" fill="#f0a05c" />
      <path d="M174 32l14 7v23h-14z" fill="#b35941" />
      <path d="M148 33l26-5 17 7v5l-17-6-26 5z" fill="#723439" />
      <path d="M155 30v-6l18-4 12 6v7l-12-5z" fill="#ca694a" />
      <path d="M155 40h3v9h-3zm6-1h3v9h-3zm6-2h3v9h-3z" fill="#804039" />
      <path d="M136 58q36 8 75-14m-44-24V5m-6 6 13-2" stroke="#573239" strokeWidth="1.25" fill="none" />
      <path d="M69 121V84l26-6 16 6v39m57 5V85l45-17v60" fill="#3c2732" />
      <path d="M178 93l4 2v12l-4-1zm8 4 5-2v10l-5 2z" fill="#e7944c" />
      <path d="M8 121l81-12 32 6 37-6 39-2 14 26H8z" fill="#281e2a" />
      <path
        d="M49 73c13-23 23-19 35-16-5-7-21-6-26-21 12-1 24 6 30 16-2-17 7-24 21-26-8 9-11 13-14 24 14-13 30-7 38-1-14 0-23 3-32 8 13-3 25 4 26 15-10-6-17-7-27-7l-6-3c0 18-3 37-8 58H73c8-20 11-35 14-58L77 80l-3-12-19 5z"
        fill="#2a2130"
      />
    </>
  );
}

function Grove() {
  // Isometric blocks, each top surface is aligned with its two visible sides.
  function block(x: number, y: number, w: number, h: number, top: string, left: string, right: string) {
    const half = w / 2;
    return (
      <g transform={`translate(${x} ${y})`}>
        <path d={`M0 0l${w} ${half} -${w} ${half} -${w} -${half}Z`} fill={top} />
        <path d={`M0 ${w}l-${w} -${half}v${h}l${w} ${half}Z`} fill={left} />
        <path d={`M0 ${w}l${w} -${half}v${h}l-${w} ${half}Z`} fill={right} />
      </g>
    );
  }
  return (
    <>
      <path fill="#c1ffec" opacity=".33" d="M68 35h8V24h20v7h14v8H68zm98-8h8V16h26v11z" />
      <path fill="#478a91" d="M35 88h34V65h16v-8h25v18h44V60h13V40h24v10h12v73H35z" />
      <path fill="#29636a" d="M0 111h60V86h33V73h19v8h41V65h19v-7h27v63H0z" />
      {block(132, 65, 41, 20, '#a7d870', '#986256', '#563c47')}
      {block(132, 61, 41, 9, '#b1e675', '#659749', '#407553')}
      {block(101, 74, 20, 19, '#9bdf72', '#649649', '#405c4c')}
      {block(88, 80, 15, 12, '#8dc861', '#4f7c42', '#315a4c')}
      {block(179, 80, 25, 20, '#86cd65', '#58964d', '#264949')}
      {block(136, 47, 10, 26, '#6d5640', '#975c3e', '#53383c')}
      {block(136, 24, 28, 21, '#92cb4c', '#5aa64c', '#237961')}
      {block(157, 27, 17, 17, '#90dc58', '#69b448', '#22815f')}
      {block(129, 13, 20, 18, '#bcf376', '#7cc84d', '#429e50')}
      {block(112, 38, 12, 12, '#a6d74f', '#67a840', '#317956')}
      {block(166, 70, 8, 7, '#c4f686', '#7bc349', '#479759')}
      <path d="M70 128v-23l21-10 38 18 44-21 28 9v32z" fill="#182c38" opacity=".55" />
      <path stroke="#e1ff9d" strokeWidth="2" d="M90 84v-6m4 8v-4m60-5v-6m23 16v-4" />
    </>
  );
}

function Rift() {
  return (
    <>
      <circle cx="135" cy="55" r="38" stroke="#ff9893" opacity=".34" fill="none" />
      <circle cx="135" cy="55" r="44" stroke="#ffb096" opacity=".45" strokeDasharray="1 9" fill="none" />
      <path d="M29 114l35-39 6-38 18 30 6-7 31 36 42-38 18-29 12 20 8 76z" fill="#713141" />
      <path d="M26 50l44 46 15-21 14 27 33-9 31-16 7 11 19-36 24 10v75H26z" fill="#421e34" />
      <path d="M140 9l18 37-25 43-21-44z" fill="#fc584b" />
      <path d="M140 9l-3 35-25 1z" fill="#ffaea0" />
      <path d="M140 9l18 37-21-2z" fill="#ff704c" />
      <path d="M112 45l25-1-4 45z" fill="#ed364a" />
      <path d="M158 46l-21-2-4 45z" fill="#b0193e" />
      <path d="M140 9l-11 36 4 44 5-45z" fill="#fff1d2" />
      <path d="M137 44l21 2-23 2-23-3z" fill="#ffc371" />
      <path d="M96 48l14 16-1 16-12-16zm77 1-13 11-4 17 13-12z" fill="#e54a59" />
      <path d="M96 48l14 16-1 16zm77 1-13 11-4 17z" fill="#ffb193" />
      <path d="M64 120l24-17 10-10 36-8 38 8 7 10 23 14v10H64z" fill="#211624" />
      <path d="M98 93l36-8 38 8-38 8z" fill="#8a3440" />
      <path d="M109 93l25-5 27 5-27 4z" fill="#ff8758" />
      <path d="M112 32l-7-15 1 11zm63-14-6 16 6-6zm-23 94 13-9-9 2zM81 57l4 3-3-11z" fill="#ffcc89" />
      <g fill="#ffc58a">
        {[
          [84, 22],
          [106, 82],
          [158, 16],
          [93, 38],
          [171, 88],
          [184, 75],
          [160, 32],
          [114, 103],
        ].map(([x, y]) => (
          <circle key={x} cx={x} cy={y} r="1.5" />
        ))}
      </g>
    </>
  );
}

const Artwork = memo(({ game }: { game: Game }) => (
  <svg viewBox="0 0 196 120" aria-hidden="true" focusable="false" className="game-art">
    {game === 'cs2' ? <Dusk /> : game === 'dota2' ? <Rift /> : <Grove />}
  </svg>
));

export function RoomChoice({
  game,
  name,
  mode,
  active,
  select,
}: {
  game: Game;
  name: string;
  mode: string;
  active: boolean;
  select: () => void;
}) {
  return (
    <button
      type="button"
      className="room-choice"
      data-game={game}
      aria-label={name}
      aria-pressed={active}
      onClick={select}
    >
      <Artwork game={game} />
      <span className="game-indicator" aria-hidden="true">
        {active && <Check size={13} strokeWidth={3} />}
      </span>
      <strong>{name}</strong>
      <small>{gameLabel(mode)}</small>
    </button>
  );
}
