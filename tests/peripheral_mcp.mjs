import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {mkdtemp,readdir,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {once} from 'node:events';
const root=await mkdtemp(join(tmpdir(),'f5-peripheral-mcp-'));
const child=spawn(resolve(process.argv[2]||'out/server/F5.Server.exe'),['--peripheral-mcp'],{env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:''},stdio:['pipe','pipe','inherit']});
const lines=createInterface({input:child.stdout})[Symbol.asyncIterator](),ended=once(child,'exit');
let seq=0;
function send(x){child.stdin.write(JSON.stringify(x)+'\n');}
async function rpc(method,params={}){
 const id=++seq;send({jsonrpc:'2.0',id,method,params});let timer;
 try{const r=await Promise.race([lines.next(),new Promise((_,reject)=>{timer=setTimeout(()=>reject(Error('MCP timeout')),10000);})]);assert.equal(r.done,false);const reply=JSON.parse(r.value);assert.equal(reply.id,id);return reply;}finally{clearTimeout(timer);}
}
try{
 assert.equal((await rpc('tools/list')).error.code,-32002);
 const duplicateInit=await rpc('initialize',{protocolVersion:''});
 assert.equal(duplicateInit.error.code,-32602);
 await rpc('initialize',{protocolVersion:'2025-11-25'});
 send({jsonrpc:'2.0',method:'notifications/initialized',params:{_meta:42}});
 assert.equal((await rpc('tools/list')).error.code,-32002);
 send({jsonrpc:'2.0',method:'notifications/initialized'});
 const tools=(await rpc('tools/list')).result.tools;
 assert.deepEqual(tools.map(t=>t.name),['f5_peripheral_assess']);
 assert.equal(tools[0].annotations.readOnlyHint,true);
 assert.equal(tools[0].annotations.destructiveHint,false);
 assert.deepEqual(tools[0].inputSchema.required,['findings']);
 assert.equal(tools[0].inputSchema.additionalProperties,false);
 assert.equal(tools[0].inputSchema.properties.findings.maxItems,8);
 assert.equal(tools[0].inputSchema.properties.findings.items.additionalProperties,false);
 const call=args=>rpc('tools/call',{name:'f5_peripheral_assess',arguments:args});
 const findings=[{key:'audio-right',state:'attention'},{key:'wheel-up',state:'ok'}];
 const good=await call({findings});assert.equal(good.result.isError,false);
 const report=JSON.parse(good.result.content[0].text);
 assert.equal(report.offline,true);assert.equal(report.attention,1);assert.equal(report.observed,1);assert.equal(report.unknown,6);assert.equal(report.categories.length,8);
 for(const args of [{findings:[...findings,findings[0]]},{findings:[{key:'KeyW',state:'ok'}]},{findings:[{key:'wheel-up',state:'broken'}]},{findings:[{...findings[0],count:42}]},{findings,stationId:'abc'}])assert.equal((await call(args)).result.isError,true);
 assert.equal((await rpc('tools/list',{unexpected:true})).error.code,-32602);
 assert.equal((await rpc('tools/call',{name:'f5_peripheral_assess',arguments:{findings},_meta:42})).error.code,-32602);
 assert.equal((await rpc('ping',{unexpected:true})).error.code,-32602);
 assert.equal((await call({findings:[{key:'audio-right',state:null}]})).result.isError,true);
 assert.equal((await call({findings:[null]})).result.isError,true);
 assert.ok((await rpc('ping')).result);
 assert.equal((await rpc('tools/call',{name:'f5_scenario_draft',arguments:{}})).error.code,-32602);
 child.stdin.end();assert.equal((await ended)[0],0);assert.deepEqual(await readdir(root),[]);
 console.log('PASS: isolated offline peripheral assessment MCP; bounded categories, unknown state and no database');
}finally{child.kill();await rm(root,{recursive:true,force:true});}
