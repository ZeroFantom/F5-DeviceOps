// Run with Node 22.18+ from the repository root.
import assert from 'node:assert/strict';
import {segments} from '../src/F5.Web/src/shared/charts/chartGeometry.ts';

const id=x=>x;
const rows=Array.from({length:1440},(_,t)=>({
 t:t<800?t:t+10,
 values:[t===440?null:t%33===0?0:(t*53)%213]
}));
for(const depth of [true,false]){
 const chunks=segments(rows,0,1,id,id,depth);
 // A missing value and a missing time interval both break the line.
 assert.deepEqual(chunks.map(c=>c.points.length),[440,359,640]);
 for(const {points,line,face} of chunks){
  assert.equal(!!face,depth);
  const cubic=line.split(' C').slice(1);
  assert.equal(cubic.length,points.length-1);
  for(const [i,c] of cubic.entries()){
   const lo=Math.min(points[i].y,points[i+1].y),hi=Math.max(points[i].y,points[i+1].y);
   const coords=c.split(' ').map(p=>p.split(',').map(Number));
   // A Bézier lies inside the convex hull of its control points.
   for(const [x,y] of coords)assert(x>=points[i].x&&x<=points[i+1].x&&lo<=y&&y<=hi);
   assert.deepEqual(coords[2],[points[i+1].x,points[i+1].y]);
  }
 }
}
console.log('PASS: 1440 samples, both display modes, bounded curves, null and time gaps');
