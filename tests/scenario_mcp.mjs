import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {mkdtemp, readdir, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {once} from 'node:events';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-mcp-'));
const child=spawn(exe,['--scenario-mcp'],{env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:''},stdio:['pipe','pipe','inherit']});
const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
const ended=once(child,'exit');
let seq=0;
async function next(){let timer;try{const result=await Promise.race([lines.next(),new Promise((_,reject)=>{timer=setTimeout(()=>reject(Error('MCP timeout')),10000);})]);assert.equal(result.done,false);return JSON.parse(result.value);}finally{clearTimeout(timer);}}
function send(value){child.stdin.write(JSON.stringify(value)+'\n');}
async function rpc(method,params={}){const id=++seq;send({jsonrpc:'2.0',id,method,params});const response=await next();assert.equal(response.id,id);return response;}
try{
 assert.equal((await rpc('tools/list')).error.code,-32002);
 const duplicateInit=await rpc('initialize',{protocolVersion:''});
 assert.equal(duplicateInit.error.code,-32602);
 const ambiguousId=++seq;
 child.stdin.write('{"jsonrpc":"2.0","id":'+ambiguousId+',"method":"initialize","params":{"protocolVersion":"2025-11-25","protocolVersion":"other"}}\n');
 const ambiguous=await next();assert.equal(ambiguous.id,ambiguousId);assert.equal(ambiguous.error.code,-32602);
 const init=await rpc('initialize',{protocolVersion:'2025-11-25',capabilities:{},clientInfo:{name:'ci',version:'1'}});
 assert.equal(init.result.protocolVersion,'2025-11-25');
 send({jsonrpc:'2.0',method:'notifications/initialized',params:42});
 send({jsonrpc:'2.0',method:'notifications/initialized',unexpected:true});
 send({jsonrpc:'2.0',method:'notifications/initialized',params:{unexpected:true}});
 child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized","params":{"_meta":{},"_meta":{}}}\n');
 assert.equal((await rpc('tools/list')).error.code,-32002);
 send({jsonrpc:'2.0',method:'notifications/initialized'});
 const tools=(await rpc('tools/list')).result.tools;
 assert.deepEqual(tools.map(t=>t.name),['f5_scenario_catalog','f5_scenario_draft']);
 for(const tool of tools){assert.equal(tool.annotations.readOnlyHint,true);assert.equal(tool.annotations.destructiveHint,false);assert.equal(tool.inputSchema.additionalProperties,false);}
 assert.deepEqual(tools[0].inputSchema.required,[]);
 assert.deepEqual(tools[1].inputSchema.required,['id','name','dialog','days','steps']);
 assert.equal(tools[1].inputSchema.properties.steps.maxItems,4);
 assert.equal(tools[1].inputSchema.properties.steps.items.additionalProperties,false);
 assert.equal((await rpc('tools/list',{cursor:'invalid'})).error.code,-32602);
 assert.equal((await rpc('tools/list',{_meta:{}})).result.tools.length,2);
 const extraEnvelope=++seq;send({jsonrpc:'2.0',id:extraEnvelope,method:'tools/list',params:{},extra:true});
 const extraReply=await next();assert.equal(extraReply.id,extraEnvelope);assert.equal(extraReply.error.code,-32600);
 for(const method of ['tools/list','tools/call','ping']){
   const id=++seq;const params=method==='tools/call'?'"name":"f5_scenario_catalog","arguments":{},':'';
   child.stdin.write('{"jsonrpc":"2.0","id":'+id+',"method":"'+method+'","params":{'+params+'"_meta":{"key":1,"key":2}}}\n');
   const reply=await next();assert.equal(reply.id,id);assert.equal(reply.error.code,-32602);
 }
 assert.equal((await rpc('ping',{unexpected:true})).error.code,-32602);
 assert.equal((await rpc('tools/call',{name:'f5_scenario_catalog',arguments:{},extra:true})).error.code,-32602);
 assert.equal((await rpc('tools/call',{name:'f5_scenario_catalog',arguments:{},_meta:42})).error.code,-32602);
 send({jsonrpc:'2.0',method:'tools/call',params:{name:'f5_scenario_catalog',arguments:{}}});
 assert.ok((await rpc('ping')).result);
 const call=async(name,args={})=>await rpc('tools/call',{name,arguments:args});
 const data=r=>JSON.parse(r.result.content[0].text);
 assert.equal(data(await call('f5_scenario_catalog')).maxSteps,4);
 const args={id:'mcp-draft',name:'Проверка',dialog:'sound',days:7,steps:[{kind:'tab',name:'Запись'},{kind:'button',name:'Свойства'}]};
 const good=await call('f5_scenario_draft',args);assert.equal(good.result.isError,false);assert.deepEqual(data(good).draft.steps,args.steps);assert.equal(data(good).draft.signature,undefined);assert.equal(data(good).offline,true);
 for(const bad of [{...args,steps:[...args.steps].reverse()},{...args,steps:[{kind:'button',name:'Применить'}]},{...args,days:91},{...args,dialog:'browser'},{...args,command:'cmd'},{...args,steps:[{kind:'tab',name:'Запись',path:'x'}]}])assert.equal((await call('f5_scenario_draft',bad)).result.isError,true);
 const duplicateStep=++seq;
 child.stdin.write('{"jsonrpc":"2.0","id":'+duplicateStep+',"method":"tools/call","params":{"name":"f5_scenario_draft","arguments":{"id":"mcp-draft","name":"Fixture","dialog":"sound","days":7,"steps":[{"kind":"tab","name":"Запись","name":"Воспроизведение"}]}}}\n');
 const badStep=await next();assert.equal(badStep.id,duplicateStep);assert.equal(badStep.result.isError,true);
 assert.equal((await call('f5_scenario_publish')).error.code,-32602);
 child.stdin.write('{invalid\n');assert.equal((await next()).error.code,-32700);
 child.stdin.write('x'.repeat(33000)+'\n');assert.equal((await next()).error.code,-32600);
 assert.ok((await rpc('ping')).result);
 child.stdin.end();assert.equal((await ended)[0],0);
 assert.deepEqual(await readdir(root),[]);
 console.log('PASS: offline scenario MCP lifecycle, allowlisted drafts, invalid requests and no database');
}finally{child.kill();await rm(root,{recursive:true,force:true});}
