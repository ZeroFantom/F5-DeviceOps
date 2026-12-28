// Small structural checker for the schema subset used by the telemetry contracts.
// Not a general JSON Schema validator; other keywords and cross-field policies require separate tests.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
const spec=JSON.parse(readFileSync(new URL('../src/F5.Server/wwwroot/openapi.json',import.meta.url),'utf8'));
export function checkSchema(value,schema,path='$'){
 if(schema.$ref){
   const prefix='#/components/schemas/';
   assert(schema.$ref.startsWith(prefix),path+' unsupported ref');
   const target=spec.components.schemas[schema.$ref.slice(prefix.length)];
   assert(target,path+' unresolved schema');
   return checkSchema(value,target,path);
 }
 if(schema.anyOf){
   assert(schema.anyOf.some(s=>{try{checkSchema(value,s,path);return true;}catch{return false;}}),path+' no matching branch');
   return;
 }
 if(schema.const!==undefined)assert.deepEqual(value,schema.const,path);
 if(schema.enum)assert(schema.enum.includes(value),path+' enum');
 if(schema.type==='null')assert.equal(value,null,path);
 if(schema.type==='string'){assert.equal(typeof value,'string',path);if(schema.pattern)assert(new RegExp(schema.pattern).test(value),path+' pattern');if(schema.minLength!==undefined)assert(value.length>=schema.minLength,path);if(schema.maxLength!==undefined)assert(value.length<=schema.maxLength,path);if(schema.format==='date-time')assert(Number.isFinite(Date.parse(value)),path+' date-time');}
 if(schema.type==='boolean')assert.equal(typeof value,'boolean',path);
 if(schema.type==='number'||schema.type==='integer'){assert.equal(typeof value,'number',path);assert(Number.isFinite(value),path);if(schema.type==='integer')assert(Number.isInteger(value),path);if(schema.minimum!==undefined)assert(value>=schema.minimum,path);if(schema.maximum!==undefined)assert(value<=schema.maximum,path);}
 if(schema.type==='array'){assert(Array.isArray(value),path+' array');if(schema.minItems!==undefined)assert(value.length>=schema.minItems,path);if(schema.maxItems!==undefined)assert(value.length<=schema.maxItems,path);value.forEach((v,i)=>checkSchema(v,schema.items,path+'['+i+']'));}
 if(schema.type==='object'){
   assert(value!==null&&typeof value==='object'&&!Array.isArray(value),path+' object');
   for(const k of schema.required||[])assert(Object.hasOwn(value,k),path+'.'+k+' missing');
   for(const [k,v] of Object.entries(value)){
      if(schema.properties?.[k])checkSchema(v,schema.properties[k],path+'.'+k);
      else if(schema.additionalProperties===false)assert.fail(path+'.'+k+' unexpected');
   }
 }
}
export function checkResponse(method,path,value,status=200){
 const schema=spec.paths[path]?.[method]?.responses?.[String(status)]?.content?.['application/json']?.schema;
 assert(schema,path+' response schema missing');
 checkSchema(value,schema,path);
}
// A deliberately wrong fixture must be rejected.
assert.throws(()=>checkSchema({history:'not array'},spec.components.schemas.HardwareView));

// Contract regression fixtures: unknown tariff/state and missing required revision.
assert.throws(()=>checkSchema({name:null,existingClubs:[]},spec.components.schemas.ClubIdentity));
assert.throws(()=>checkSchema({revision:0,groups:[{id:'a'.repeat(32),name:'A',club:'B',agentIds:['b'.repeat(32)],tariffZone:'unknown'}]},spec.components.schemas.StationGroupState));
assert.throws(()=>checkSchema({id:'a'.repeat(32),name:'PC',state:'unknown',revision:0},spec.components.schemas.WebsiteStationStatus));

// Station registration must contain distinct role fields; state and result shape are not interchangeable.
assert.throws(()=>checkSchema({id:'a'.repeat(32),token:'b'.repeat(64)},spec.components.schemas.StationRegistration));
assert.throws(()=>checkSchema({id:'a'.repeat(32),status:'unknown',jobId:null},spec.components.schemas.BatchJobStatus));
assert.throws(()=>checkSchema({state:'queued',summary:'wrong'},spec.components.schemas.JobResultRequest));

// Nested heartbeat contracts: invalid AI state, RGB controller and malformed process request.
assert.throws(()=>checkSchema({at:'2026-01-01T00:00:00Z',state:'invalid'},spec.components.schemas.AiRuntime));
assert.throws(()=>checkSchema({key:'unknown',state:'observed'},spec.components.schemas.RgbProcess));
assert.throws(()=>checkSchema({requestId:'a'.repeat(32),pid:123},spec.components.schemas.ProcessClose));

// The same allowlist covers Service and Agent. In particular, recovery and RGB events are valid.
for (const code of ['server-address-recovered','ssh-repair-conflict','rgb-openrgb-fallback','rgb-mouse-failed',
                    'heartbeat-transport-failed','chrome-driver-failed']) {
  checkSchema({events:[{id:'a'.repeat(32),at:'2026-01-01T00:00:00Z',code}]},spec.components.schemas.EventBatch);
}
assert.throws(()=>checkSchema({events:[]},spec.components.schemas.EventBatch));
assert.throws(()=>checkSchema({id:'a'.repeat(32),at:'2026-01-01T00:00:00Z',code:'arbitrary'},spec.components.schemas.ClientEvent));

assert.throws(()=>checkSchema({version:'1.1.0',state:'queued',detail:''},spec.components.schemas.ReleaseReport));
assert.throws(()=>checkSchema({version:'../invalid',agentIds:['a'.repeat(32)]},spec.components.schemas.ReleaseAssignment));
