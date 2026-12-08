"""Run the actual chart function with 24 hours of data in Chromium."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import shutil
s=(Path(__file__).resolve().parents[1]/'src/F5.Server/wwwroot/app.js').read_text()
chart=s[s.index('function chart('):s.index('async function refreshHardware()')]
with sync_playwright() as p:
    browser=p.chromium.launch(headless=True,args=['--no-sandbox'],executable_path=shutil.which('chromium'))
    page=browser.new_page();page.set_content('<div id="hwLoadChart"></div>')
    page.add_script_tag(content="const $=id=>document.getElementById(id);const el=(tag,text,cls)=>{let n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n;};"+chart)
    results=page.evaluate('''()=>{const t=Date.now()-86400000,history=Array.from({length:1440},(_,i)=>({at:new Date(t+i*60000).toISOString(),cpuLoad:i===400?null:i%100,ramLoad:40,gpuLoad:70}));const series=['cpuLoad','ramLoad','gpuLoad'].map(k=>({key:k,label:k,color:'red'}));chart('hwLoadChart',history,series,100);const svg=$('hwLoadChart').querySelector('svg');return {nodes:svg.querySelectorAll('*').length,paths:svg.querySelectorAll('path').length,points:svg.querySelectorAll('circle').length,gaps:svg.querySelector('path').getAttribute('d').split(' M').length-1,commands:[...svg.querySelectorAll('path')].reduce((n,p)=>n+(p.getAttribute('d').match(/ [ML]/g)||[]).length,0)};}''')
    assert results['nodes']<30 and results['paths']==3 and results['points']==4 and results['gaps']==2 and results['commands']==4319,results
    # An isolated sample must still be visible on a long chart.
    print('PASS: 1440 readings,',results)
    browser.close()
