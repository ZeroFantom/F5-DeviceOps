"""Run the actual smooth SVG chart with 24 hours of data in Chromium."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import shutil
root=Path(__file__).resolve().parents[1]/'src/F5.Server/wwwroot'
s=(root/'app.js').read_text(encoding='utf-8')
chart=s[s.index('function chart('):s.index('async function refreshHardware()')]
with sync_playwright() as p:
    browser=p.chromium.launch(headless=True,args=['--no-sandbox'],executable_path=shutil.which('chromium'))
    page=browser.new_page();page.set_content('<div id="hwLoadChart"></div>')
    page.add_script_tag(content=(root/'visuals.js').read_text(encoding='utf-8'))
    page.add_script_tag(content="const $=id=>document.getElementById(id);const format=t=>new Date(t).toISOString();const el=(tag,text,cls)=>{let n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n;};"+chart)
    results=page.evaluate('''()=>{const t=Date.now()-86390000,history=Array.from({length:1440},(_,i)=>({at:new Date(t+i*60000).toISOString(),cpuLoad:i===400?null:i%100,ramLoad:40,gpuLoad:70}));const series=['cpuLoad','ramLoad','gpuLoad'].map(k=>({key:k,label:k,color:'red'}));chart('hwLoadChart',history,series,100);const svg=$('hwLoadChart').querySelector('svg'),paths=[...svg.querySelectorAll('path[stroke]')];return {nodes:svg.querySelectorAll('*').length,paths:paths.length,areas:svg.querySelectorAll('path:not([stroke])').length,points:svg.querySelectorAll('circle').length,commands:paths.reduce((n,p)=>n+(p.getAttribute('d').match(/ C /g)||[]).length,0)};}''')
    assert results['nodes']<80 and results['paths']==4 and results['areas']==4 and results['points']==8 and results['commands']==4315,results
    isolated=page.evaluate('''()=>{chart('hwLoadChart',[{at:new Date(Date.now()-1000).toISOString(),v:0}],[{key:'v',label:'Zero',color:'red'}],100);return {points:document.querySelectorAll('#hwLoadChart circle').length,paths:document.querySelectorAll('#hwLoadChart path').length}}''')
    assert isolated=={'points':1,'paths':0},isolated
    print('PASS: 1440 readings, monotone curves, missing data gaps and bounded SVG nodes',results)
    browser.close()
