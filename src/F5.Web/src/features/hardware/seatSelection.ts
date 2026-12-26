import { seatMatch, type Seat, type Preferences } from './seatMatch.ts';

export interface GameObservation { id:string; station:string; club:string; at:string; fresh:boolean; serviceOnline:boolean; game:{name:string; launcher:string; productId?:string|null; evidence?:string|null; drive?:string|null; buildVersion?:string|null} }
export interface ActivityObservation { id:string; state:'likely-occupied'|'likely-idle'|'unknown'; reason:string; validUntil:string|null; usageAt:string|null; hardwareAt:string|null }
export interface TimedActivity { observation:ActivityObservation; serverAt:string; receipt:number }
export interface Point {stationId:string; x:number; y:number}

/** An observation of installation is never a guarantee of playability or availability. */
export function gameMatch(wanted:string, observations:GameObservation[], snapshotValid:boolean) {
  if (!wanted) return {rank:0, label:'Игра не задана'};
  if (!snapshotValid) return {rank:1,label:'Опись не получена / устарела'};
  if (observations.some(x=>x.fresh && x.serviceOnline && x.game.evidence==='manifest')) return {rank:0,label:'Свежий манифест и папка'};
  return {rank:1,label:observations.length?'Есть частичные или устаревшие признаки':'Нет записи в доступной описи'};
}
export function activityState(x:TimedActivity|undefined, now:number) {
  if (!x || x.observation.state==='unknown') return 'unknown';
  const elapsed=now-x.receipt, server=Date.parse(x.serverAt), valid=Date.parse(x.observation.validUntil??'');
  return !Number.isFinite(server)||!Number.isFinite(valid)||elapsed<0||elapsed>20000||server+elapsed+2000>valid ? 'unknown' : x.observation.state;
}
export function combinedMatch(seat:Seat, prefs:Preferences,wanted:string,obs:GameObservation[], snapshotValid:boolean) {
  const hardware=seatMatch(seat,prefs),game=gameMatch(wanted,obs,snapshotValid);
  return {rank:Math.max(hardware.rank,game.rank),hardware,game};
}

/** A group must be within one existing club even when adjacency is not requested. */
export function clubGroup<T extends {club:string}>(candidates:T[],count:number):T[] {
  if(!Number.isInteger(count)||count<1||count>20)return [];
  for(const first of candidates){const group=candidates.filter(x=>x.club===first.club).slice(0,count);if(group.length===count)return group;}
  return [];
}

/** Use only explicit neighboring grid cells in one club. No PC-number inference. */
export function adjacentGroup<T extends {id:string;club:string}>(candidates:T[], points:Point[], count:number):T[] {
  if (!Number.isInteger(count)||count<1||count>20) return [];
  if (count===1) return candidates.slice(0,1);
  const positions=new Map(points.filter(p=>Number.isInteger(p.x)&&Number.isInteger(p.y)).map(p=>[p.stationId,p]));
  for(const first of candidates){
    const p=positions.get(first.id);if(!p)continue;
    const group=[first],seen=new Set([first.id]);
    for(let i=0;i<group.length&&group.length<count;i++){
      const a=positions.get(group[i].id)!;
      for(const row of candidates){
        const b=positions.get(row.id);
        if(!seen.has(row.id)&&row.club===first.club&&b&&Math.abs(a.x-b.x)+Math.abs(a.y-b.y)===1){group.push(row);seen.add(row.id);if(group.length===count)break;}
      }
    }
    if(group.length===count)return group;
  }
  return [];
}

/** Read bounded, sequential pages; never present a truncated result as complete. */
export async function collectPages<T>(load:(page:number)=>Promise<{rows:T[];page:number;total:number;size:number}>,maxPages=100) {
  const rows:T[]=[];let total=0;
  for(let page=0;page<maxPages;page++){
    const result=await load(page);
    if(result.page!==page||!Number.isInteger(result.total)||result.total<0||!Number.isInteger(result.size)||result.size<=0||result.rows.length>result.size) return {rows,complete:false};
    if(page&&result.total!==total)return {rows,complete:false};
    total=result.total;rows.push(...result.rows);
    if(rows.length>=total)return {rows,complete:rows.length===total};
    if(result.rows.length!==result.size)return {rows,complete:false};
  }
  return {rows,complete:false};
}
