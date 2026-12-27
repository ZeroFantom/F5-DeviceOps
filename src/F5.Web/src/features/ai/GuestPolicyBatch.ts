import { ApiError } from '../../shared/api/http.ts';

export type PolicyResult = { ids: string[]; state: 'saved' | 'rejected' | 'unknown' | 'not-sent' };
/** Exactly one bounded request per chunk; never retry an uncertain write. */
export async function saveGuestPolicy(ids: string[], send: (ids: string[]) => Promise<unknown>, report: (r: PolicyResult[])=>void, expire: ()=>void) {
  const results: PolicyResult[] = [];
  for (let i=0;i<ids.length;i+=100) {
    const chunk=ids.slice(i,i+100);
    try {
      await send(chunk);
      results.push({ids:chunk,state:'saved'});
    } catch (error) {
      const status=error instanceof ApiError?error.status:0;
      const rejected=[400,401,403,404,409,422,429].includes(status);
      results.push({ids:chunk,state:rejected?'rejected':'unknown'});
      if (!rejected || status===401 || status===403 || status===429) {
        if(i+100<ids.length)results.push({ids:ids.slice(i+100),state:'not-sent'});
        report([...results]);
        if(status===401)expire();
        return;
      }
    }
    report([...results]);
  }
}
