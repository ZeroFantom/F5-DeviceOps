// Run from the repository root with Node 22.18+.
import assert from 'node:assert/strict';
import {policyTargets,toggleTargets} from '../src/F5.Web/src/features/policies/PolicyTargets.ts';

const station=(id,club='Север')=>({id,name:'ПК '+id,club});
const stations=['a','b','c','d','e'].map(id=>station(id));
const groups=[
 {id:'g1',name:'Зал 1',club:'Север',agentIds:['a','a','deleted','b'],tariffZone:'vip'},
 {id:'g2',name:'Зал 2',club:'Север',agentIds:['c','b'],tariffZone:'vip'},
 {id:'g3',name:'Тренировка',club:'Север',agentIds:['d'],tariffZone:null},
 {id:'g4',name:'Удалённые',club:'Север',agentIds:['deleted'],tariffZone:'elite'},
];
const layout={revision:5,seats:[
 {stationId:'a',x:2,y:3}, {stationId:'b',x:4,y:4}, {stationId:'c',x:5,y:3},
 {stationId:'d',x:2,y:5}, {stationId:'e',x:23,y:17}, {stationId:'deleted',x:3,y:3},
],zones:[
 {name:'VIP',x:2,y:3,width:3,height:2}, {name:'Справа',x:5,y:3,width:1,height:2},
 {name:'Снизу',x:2,y:5,width:3,height:1}, {name:'Угол',x:23,y:17,width:1,height:1},
 {name:'Пустая',x:0,y:0,width:1,height:1}
]};
const snapshot=structuredClone([stations,groups,layout]);
const result=policyTargets(stations,groups,layout);
assert.deepEqual(result.map(({type,label,ids})=>[type,label,ids]),[
 ['group','Зал 1',['a','b']],['group','Зал 2',['c','b']],['group','Тренировка',['d']],
 ['tariff','VIP',['a','b','c']],['map','VIP',['a','b']],['map','Справа',['c']],
 ['map','Снизу',['d']],['map','Угол',['e']]
]);
assert.equal(new Set(result.map(t=>t.key)).size,result.length);
assert.deepEqual(policyTargets(stations,groups),result.slice(0,4));
assert.deepEqual(policyTargets(stations,groups,null),result.slice(0,4));
assert.deepEqual(policyTargets([],groups,layout),[]);
assert.deepEqual([stations,groups,layout],snapshot);

// Map seats have no club field. Partition a shared rectangle by the registered station's club.
const mixed=policyTargets([...stations,station('f','Юг'),station('d','Юг')],[
 ...groups,{...groups[0],club:'Юг',agentIds:['a','d','f']}
],{...layout,seats:[...layout.seats,{stationId:'f',x:3,y:4},{stationId:'f',x:3,y:4}]});
assert.equal(new Set(mixed.map(t=>t.key)).size,mixed.length);
assert.deepEqual(mixed.filter(t=>t.label.endsWith(' · Юг')).map(t=>[t.type,t.ids]),[
 ['group',['f']],['tariff',['f']],['map',['f']]
]);
assert.deepEqual(mixed.find(t=>t.type==='tariff'&&t.label==='VIP · Север').ids,['a','b','c']);
assert.deepEqual(mixed.find(t=>t.type==='map'&&t.label==='VIP · Север').ids,['a','b']);
assert(!mixed.some(t=>t.ids.includes('d')||t.ids.includes('deleted')));
assert.deepEqual(mixed.find(t=>t.label==='Зал 1 · Север').key,result[0].key);

const selected=Object.freeze(['e','a','a']);
const members=Object.freeze(['a','b','b']);
assert.deepEqual(toggleTargets(selected,members),['e','a','b']);
assert.deepEqual(toggleTargets(['a','c','b','c'],members),['c']);
assert.deepEqual(toggleTargets(selected,[]),['e','a']);
assert.deepEqual(toggleTargets([],members),['a','b']);
assert.deepEqual(toggleTargets(['b','a'],members),[]);
console.log('PASS: policy groups, tariff unions, map edges, isolated clubs and selection toggles');
