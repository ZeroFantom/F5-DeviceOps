import { useEffect, useState } from 'react';
import { ApiError, messageOf, readAdmin } from '../../shared/api/api';
import type { PageProps } from '../../shared/hooks/useResource';
import { collectPages, type GameObservation, type ActivityObservation, type TimedActivity } from './seatSelection';

type State<T>={key:string; rows:T[]; complete:boolean; receipt:number; error:string};
/** Expensive fleet-wide searches run on explicit refresh, not on every keystroke or heartbeat. */
export function useSeatEvidence(expanded:boolean,game:string,props:PageProps,epoch:number){
  const [games,setGames]=useState<State<GameObservation>|null>(null),[activity,setActivity]=useState<State<TimedActivity>|null>(null),[now,setNow]=useState(performance.now());
  const {session,onExpire}=props;
  useEffect(()=>{
    if(!expanded)return;
    const controller=new AbortController(),signal=controller.signal;
    setGames(null);setActivity(null);setNow(performance.now());
    const failure=(e:unknown)=>{if(e instanceof ApiError&&e.status===401)onExpire();return messageOf(e);};
    if(game)void collectPages(async page=>{
      return readAdmin<{rows:GameObservation[];page:number;total:number;size:number}>('/software/games?'+new URLSearchParams({query:game,page:String(page),size:'100'}),session,signal);
    }).then(r=>{if(!signal.aborted)setGames({key:game,...r,receipt:performance.now(),error:''});}).catch(e=>{if(!signal.aborted)setGames({key:game,rows:[],complete:false,receipt:performance.now(),error:failure(e)});});
    void collectPages(async page=>{
      const r=await readAdmin<{at:string;rows:ActivityObservation[];page:number;total:number;pageSize:number}>('/analytics/station-activity?'+new URLSearchParams({page:String(page)}),session,signal);
      const receipt=performance.now();return {...r,size:r.pageSize,rows:r.rows.map(observation=>({observation,serverAt:r.at,receipt}))};
    }).then(r=>{if(!signal.aborted)setActivity({key:'activity',...r,receipt:performance.now(),error:''});}).catch(e=>{if(!signal.aborted)setActivity({key:'activity',rows:[],complete:false,receipt:performance.now(),error:failure(e)});});
    const tick=()=>setNow(performance.now()),timer=window.setInterval(tick,1000);
    document.addEventListener('visibilitychange',tick);
    return ()=>{controller.abort();window.clearInterval(timer);document.removeEventListener('visibilitychange',tick);};
  },[expanded,game,epoch,session,onExpire]);
  const gameData=games?.key===game?games:null;
  return {games:gameData,activity,now:Math.max(now,gameData?.receipt??0,activity?.receipt??0),gameValid:!!gameData&&!gameData.error&&now-gameData.receipt<60000};
}
