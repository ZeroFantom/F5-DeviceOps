import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {crc32} from 'node:zlib';
import {request as httpRequest} from 'node:http';
import {once} from 'node:events';
import {writeFile,readdir,mkdir,readFile} from 'node:fs/promises';
import {join} from 'node:path';
import {ownerFixture,staffFixture} from './initialized_fixture.mjs';

// Synthetic VODKA slot, stored without compression and larger than the normal HTTP limit.
function slot(seed,folders=['SARC0011~f3ad39e1a05a846c']){
    const u16=n=>{const b=Buffer.alloc(2);b.writeUInt16LE(n);return b;};
    const u32=n=>{const b=Buffer.alloc(4);b.writeUInt32LE(n);return b;};
    const local=[],central=[];
    let offset=0;
    for(const folder of folders){
        const fields=[folder.slice(0,8),folder.slice(0,8),'Save Game Data','Save Game Header'];
        const manifest=Buffer.concat(fields.flatMap(s=>[u32(s.length),Buffer.from(s)]));
        for(const [id,data] of [['0',Buffer.alloc(600*1024/folders.length,seed)],['1',Buffer.from([1])],['manifest',manifest]]){
            const name=Buffer.from(folder+'/v3/'+id);
            const info=[u16(20),u16(0),u16(0),u16(0),u16(33),u32(crc32(data)),u32(data.length),u32(data.length),u16(name.length),u16(0)];
            const header=Buffer.concat([u32(0x04034b50),...info,name]);
            local.push(header,data);
            central.push(Buffer.concat([u32(0x02014b50),u16(20),...info,u16(0),u16(0),u16(0),u32(0),u32(offset),name]));
            offset+=header.length+data.length;
        }
    }
    const index=Buffer.concat(central);
    return Buffer.concat([...local,index,u32(0x06054b50),u32(0),u16(central.length),u16(central.length),u32(index.length),u32(offset),u16(0)]);
}

// Match the station's Expect: 100-continue handshake. Sending a large body
// concurrently with a header-only rejection can reset the socket on Windows.
async function send(url,options){
    if(!Buffer.isBuffer(options.body))return fetch(url,options);
    const {body,headers,...rest}=options;
    const upload=httpRequest(url,{...rest,agent:false,headers:{...headers,
        'Content-Length':body.length,Expect:'100-continue'}});
    const result=once(upload,'response');
    upload.once('continue',()=>upload.end(body));
    upload.flushHeaders();
    try{
        const [response]=await result;
        const chunks=[];
        for await(const part of response)chunks.push(part);
        return new Response(chunks.length?Buffer.concat(chunks):null,{
            status:response.statusCode,headers:response.headers
        });
    }finally{upload.destroy();}
}

export async function testGtaSaves({base,root,call,key,a,b,restart}){
    const sha=value=>createHash('sha256').update(value).digest('hex').toUpperCase();
    const tag=bytes=>'"'+sha(bytes)+'"';
    const credentials={nick:'TravelGuest',password:'travel-fixture-password'};
    const profile=(pc,action='login',body=credentials)=>call('agent/'+pc.id+'/guest-account/'+action,'POST',pc.token,body);
    async function request(pc,guest,body,headers={},path='gaming-profile/gta6'){
        const res=await send(base+'/api/v1/agent/'+pc.id+'/'+path,{
            method:body?'PUT':'GET',body,signal:AbortSignal.timeout(10000),
            headers:{Authorization:'Bearer '+pc.token,...(guest?{'X-F5-Guest-Session':guest.token}:{}),
                ...(body?{'Content-Type':'application/zip','X-F5-Confirmed':'true'}:{}),...headers}
        });
        assert.equal(res.headers.get('cache-control'),'no-store');
        const bytes=Buffer.from(await res.arrayBuffer());
        if(res.status===200){
            assert.equal(res.headers.get('content-type'),'application/zip');
            assert.equal(Number(res.headers.get('content-length')),bytes.length);
        }
        return {status:res.status,tag:res.headers.get('etag'),bytes};
    }
    const extra='SARC0012~f3ad3ce1a05a8985';
    const first=slot(1,['SARC0011~f3ad39e1a05a846c',extra]),second=slot(2,[extra]),third=slot(3);
    const club=sha('LAB'),slug=club.slice(0,16);
    const folder='F5-DeviceOps/clubs/'+slug+'/.f5-gta6';
    const storage=join(root,'club-files',slug,folder);
    const factoryHash='794F936613BB8B57D6A2348C651B3677C6DBF22C987D6D3EF252F6B76B5D8382';
    const status=(pc,session,expected=200)=>call('agent/'+pc.id+'/gaming-profile/gta6/status','GET',pc.token,undefined,expected,session?.token??null);
    const empty={saved:false,bytes:0,slots:0,updatedAt:null,viceLink:true};
    const starter=()=>request(a,null,null,{},'gta6-base');
    const stationSettings=(pc=a)=>call('agent/'+pc.id+'/gta6-settings','GET',pc.token);
    async function login({login,password}){
        const res=await fetch(base+'/api/v1/auth/session',{method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({login,password})});
        assert.equal(res.status,200);
        return {Cookie:res.headers.get('set-cookie').split(';')[0],Authorization:'Bearer '+(await res.json()).token};
    }
    const admin=async (headers,expected,body,suffix)=>{
        const zip=Buffer.isBuffer(body),lan=body&&!zip;
        const res=await send(base+'/api/v1/admin/gta6'+(suffix??(lan?'/lan':'')),{
            method:body?'POST':'GET',headers:{...headers,...(body?{'Content-Type':zip?'application/zip':'application/json'}:{})},
            body:lan?JSON.stringify(body):body,signal:AbortSignal.timeout(10000)
        });
        if(Array.isArray(expected))assert(expected.includes(res.status),res.status);
        else assert.equal(res.status,expected);
        if(expected===200)return res.json();
        await res.arrayBuffer();
        return res.status;
    };
    const readOne=(headers,expected=200,id=a.id)=>admin(headers,expected,undefined,'?stationId='+encodeURIComponent(id));
    const setOne=(headers,expected,change)=>admin(headers,expected,change,'/lan/station');
    const owner=await login(ownerFixture),staff=await login(staffFixture);
    const enable={enabled:true,confirmed:true};
    const menu={language:'en',expectedLanguage:'keep',confirmed:true};
    const assignment={...menu,stationId:a.id,language:'keep',expectedLanguage:'inherit',expectedClubLanguage:'en'};
    for(const headers of [staff,{Authorization:'Bearer '+key}]){
        await admin(headers,403);
        await admin(headers,403,third);
        await admin(headers,403,enable);
        await admin(headers,403,menu);
        await readOne(headers,403);
        await setOne(headers,403,assignment);
    }
    await admin({...owner,Origin:'https://other.invalid'},401,third);
    await admin(owner,400,{enabled:true,confirmed:false});
    await admin(owner,400,{confirmed:true});
    await call('agent/'+a.id+'/gta6-settings','GET',b.token,undefined,401);
    const {viceLinkRussian}=await admin(owner,200);
    assert.equal(typeof viceLinkRussian,'boolean');
    const initial={baseSha256:factoryHash,viceLink:false,viceLinkRussian,viceLinkLanguage:viceLinkRussian?'ru':'keep'};
    assert.deepEqual(await admin(owner,200),initial);
    assert.deepEqual(await stationSettings(),initial);
    await admin({...owner,Origin:'https://other.invalid'},401,menu);
    await admin(owner,400,{...menu,confirmed:false});
    await admin(owner,400,{...menu,enabled:true});
    await admin(owner,400,{...menu,language:'en\nport=42'});
    await admin(owner,400,{...menu,expectedLanguage:undefined});
    if(!viceLinkRussian)await admin(owner,400,{...menu,language:'ru'});
    assert.deepEqual(await stationSettings(),initial);
    await admin(owner,204,{...menu,expectedLanguage:initial.viceLinkLanguage});
    await admin(owner,409,{...menu,expectedLanguage:initial.viceLinkLanguage,language:'ar'});
    assert.deepEqual(await stationSettings(),{...initial,viceLinkLanguage:'en'});
    // An override is a rule for the registered station, not an acknowledgement from the current client.
    const english={...initial,viceLinkLanguage:'en'};
    assert.deepEqual(await readOne(owner),{...english,stationId:a.id,stationLanguage:'inherit',effectiveLanguage:'en'});
    await readOne(owner,400,'../');
    await admin(owner,400,undefined,'?stationId='+a.id+'&stationId='+b.id);
    await readOne(owner,404,'f'.repeat(32));
    await setOne(owner,404,{...assignment,stationId:'f'.repeat(32)});
    await setOne({...owner,Origin:'https://other.invalid'},401,assignment);
    for(const patch of [{confirmed:false},{stationId:'../'},{stationId:undefined},{expectedClubLanguage:undefined},
        {expectedLanguage:undefined},{language:'en\nport=42'},{enabled:true},{expectedClubLanguage:'inherit'}])
        await setOne(owner,400,{...assignment,...patch});
    if(!viceLinkRussian)await setOne(owner,400,{...assignment,language:'ru'});
    await admin(owner,400,{...assignment,expectedLanguage:'en'});
    await admin(owner,400,{...menu,language:'inherit',expectedLanguage:'en'});
    await admin(owner,400,{...menu,language:'ar',expectedLanguage:'en'},'/lan?stationId='+a.id);
    const edits=await Promise.all(['ar','keep'].map(language=>setOne(owner,[204,409],{...assignment,language})));
    assert.deepEqual([...edits].sort(),[204,409]);
    if(edits[0]===204)await setOne(owner,204,{...assignment,expectedLanguage:'ar'});
    assert.deepEqual(await readOne(owner),{...english,stationId:a.id,stationLanguage:'keep',effectiveLanguage:'keep'});
    assert.deepEqual(await admin(owner,200),english);
    assert.deepEqual(await stationSettings(),{...english,viceLinkLanguage:'keep'});
    assert.deepEqual(await stationSettings(b),english);
    assert.deepEqual(await call('agent/'+b.id+'/gta6-settings?stationId='+a.id,'GET',b.token),english);
    const installed=await starter();
    assert.equal(installed.status,200);
    assert.equal(sha(installed.bytes),factoryHash);
    assert.equal(sha(await readFile(join(storage,'gta6-base.zip'))),factoryHash);
    await writeFile(join(root,'gta6-base.zip'),'broken');
    assert.equal((await starter()).status,503);
    await admin(owner,204,third);
    await admin(owner,400,second); // Valid progress, wrong starter slot.
    await admin(owner,400,Buffer.from('invalid'));
    // The limit must be checked before receiving any bytes of an oversized archive.
    const oversized=httpRequest(base+'/api/v1/admin/gta6',{
        method:'POST',signal:AbortSignal.timeout(10000),headers:{
            ...owner,Expect:'100-continue','Content-Type':'application/zip','Content-Length':8*1024*1024+1
        }
    });
    const limit=once(oversized,'response');
    oversized.flushHeaders();
    const [tooLarge]=await limit;
    oversized.destroy();
    assert.equal(tooLarge.statusCode,413);
    await admin(owner,204,enable);
    await admin(owner,204,{...menu,language:'ar',expectedLanguage:'en'});
    const active={...initial,baseSha256:sha(third),viceLink:true,viceLinkLanguage:'ar'};
    assert.deepEqual(await admin(owner,200),active);
    assert.deepEqual(await stationSettings(),{...active,viceLinkLanguage:'keep'});
    assert.deepEqual(await stationSettings(b),active);
    const restore={...assignment,language:'inherit',expectedLanguage:'keep'};
    await setOne(owner,409,restore); // The club changed from English to Arabic since the owner's review.
    const assigned=viceLinkRussian?'ru':'en';
    await setOne(owner,204,{...restore,language:assigned,expectedClubLanguage:'ar'});
    assert.deepEqual(await stationSettings(),{...active,viceLinkLanguage:assigned});
    assert.equal((await request({...a,token:b.token},null,null,{},'gta6-base')).status,401);
    assert.deepEqual(await starter(),{status:200,tag:tag(third),bytes:third});

    await call('admin/guest-support/config','POST',key,{agentIds:[a.id,b.id],enabled:true,confirmed:true},204);
    await call('admin/guest-support/accounts','POST',key,{agentIds:[a.id,b.id],enabled:true,confirmed:true},204);
    const player=await profile(a,'register');
    const other=await profile(b,'register',{...credentials,nick:'OtherGuest'});
    await status(a,null,403);
    await status(a,other,403);
    assert.deepEqual(await status(a,player),empty);
    assert.equal((await call('agent/'+a.id+'/game-rooms/lobby','GET',a.token,undefined,200,player.token)).viceLinkEnabled,true);
    const create={'If-None-Match':'*'};
    const update={'If-Match':tag(first)};
    assert.equal((await request(a,null)).status,403);
    assert.equal((await request(a,other)).status,403);
    assert.equal((await request({...a,token:a.serviceToken},player)).status,401);
    assert.equal((await request(a,player,first,{...create,'X-F5-Confirmed':'false'})).status,400);
    assert.equal((await request(a,player,first)).status,428);
    assert.equal((await request(a,player,Buffer.from('invalid'),create)).status,400);
    assert.equal((await request(a,player)).status,404);
    const saved=await request(a,player,first,create);
    assert.equal(saved.status,204);assert.equal(saved.tag,tag(first));
    const uploaded=await status(a,player);
    assert(Number.isFinite(Date.parse(uploaded.updatedAt)));
    assert.deepEqual(uploaded,{saved:true,updatedAt:uploaded.updatedAt,bytes:first.length,slots:2,viceLink:true});
    assert.deepEqual(await status(b,other),empty);
    assert.equal((await request(a,player,second,create)).status,412);
    assert.equal((await request(b,other,null,{},'gaming-profile/gta6?profile='+player.profile.id)).status,404);
    assert.equal((await request(b,other,second,update)).status,412);
    assert.deepEqual(await request(a,player),{status:200,tag:tag(first),bytes:first});

    // Change stations after the server authorizes the upload and starts reading the body.
    const pending=httpRequest(base+'/api/v1/agent/'+a.id+'/gaming-profile/gta6',{
        method:'PUT',signal:AbortSignal.timeout(10000),headers:{
            Authorization:'Bearer '+a.token,'X-F5-Guest-Session':player.token,Expect:'100-continue',
            'Content-Type':'application/zip','Content-Length':second.length,'X-F5-Confirmed':'true',...update
        }
    });
    const answer=once(pending,'response');
    const ready=once(pending,'continue');
    pending.flushHeaders();
    await ready;
    const moved=await profile(b);
    pending.end(second);
    const [rejected]=await answer;
    rejected.resume();
    assert.equal(rejected.statusCode,403);
    assert.equal((await request(a,player,second,update)).status,403);
    await status(a,player,403);
    assert.deepEqual(await status(b,moved),uploaded);
    assert.deepEqual(await request(b,moved),{status:200,tag:tag(first),bytes:first});
    const writes=await Promise.all([second,third].map(bytes=>request(b,moved,bytes,update)));
    assert.deepEqual(writes.map(r=>r.status).sort(),[204,412]);
    const latest=writes[0].status===204?second:third;
    await restart();
    const nextOwner=await login(ownerFixture);
    assert.deepEqual(await stationSettings(),{...active,viceLinkLanguage:assigned});
    assert.deepEqual(await readOne(nextOwner),{...active,stationId:a.id,stationLanguage:assigned,effectiveLanguage:assigned});
    await setOne(nextOwner,204,{...restore,expectedClubLanguage:'ar',expectedLanguage:assigned});
    assert.deepEqual(await readOne(nextOwner),{...active,stationId:a.id,stationLanguage:'inherit',effectiveLanguage:'ar'});
    assert.deepEqual(await stationSettings(),active);
    await admin(nextOwner,204,{...enable,enabled:false});
    assert.deepEqual(await stationSettings(),{...active,viceLink:false});
    await admin(nextOwner,204,{...menu,language:initial.viceLinkLanguage,expectedLanguage:'ar'});
    assert.deepEqual(await stationSettings(),{...initial,baseSha256:sha(third)});
    const returned=await profile(a);
    assert.deepEqual(await request(a,returned),{status:200,tag:tag(latest),bytes:latest});
    assert.deepEqual(await starter(),{status:200,tag:tag(third),bytes:third});

    assert.equal((await status(a,returned)).slots,1);
    assert.equal((await status(a,returned)).viceLink,false);
    assert.equal((await call('agent/'+a.id+'/game-rooms/lobby','GET',a.token,undefined,200,returned.token)).viceLinkEnabled,false);
    assert.equal(sha(await readFile(join(storage,'gta6-base.zip'))),factoryHash);
    assert.deepEqual((await readdir(storage)).sort(),[player.profile.id+'.zip','gta6-base.zip'].sort());
    await call('admin/storage/files?club=LAB&path='+encodeURIComponent(folder),'GET',key,undefined,400);
    // A broken NAS configuration must never silently select the local copy.
    await mkdir(join(root,'club-storage'),{recursive:true});
    await writeFile(join(root,'club-storage',club+'.json'),'{}');
    await status(a,returned,503);
    assert.equal((await request(a,returned)).status,503);
    assert.equal((await request(a,returned,first,{'If-Match':tag(latest)})).status,503);
    console.log('PASS: GTA 6 owner settings, Vice Link station policy, inheritance, stale edits, starter installation, widget status, consent, guest isolation, station move, concurrent writes, restart and NAS failure');
}
