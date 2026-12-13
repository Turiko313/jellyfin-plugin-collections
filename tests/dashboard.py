"""Exercise the embedded page in a local browser with synthetic records."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os

template=(Path(__file__).parents[1]/'src'/'dashboard.html').read_text(encoding="utf-8")
script="""
const member=(Id,Title)=>({Id,Title});
const a={Name:'Le voyage',Id:'aaaaaaaa',Members:[member(1,'Partie I'),member(2,'Partie II')]};
const b={Name:'Le voyage <b>bis</b>',Id:'bbbbbbbb',Members:[member(1,'Partie I'),member(3,'Partie III')]};
const group={Cards:[a,b],Kind:'Fusion',Stamp:'1234'};
window.calls=[];
const state={Total:2,Groups:[group],Empty:[],History:[]};
window.ApiClient={getUrl:x=>x,ajax:async o=>{
 if(o.type=='GET')return state;
 calls.push(o);
 if(o.url.endsWith('Merge')){
  state.Total=1;state.Groups=[];
  state.History=[{Name:'Le voyage',Id:'abcd',Created:new Date(),Status:'Fusionnée'}];
 }else{state.Total=2;state.Groups=[group];state.History[0].Status='Restaurée';}
 return {Success:true};
}};
"""
with sync_playwright() as p:
    browser=p.chromium.launch(channel=os.getenv('TEST_BROWSER','chrome'),headless=True)
    page=browser.new_page(viewport=dict(width=1100,height=900))
    errors=[]
    page.on('pageerror',lambda e: errors.append(str(e)))
    page.set_content(template.replace('<script>', '<script>'+script+'</script><script>'))
    page.locator('#caPage').dispatch_event('pageshow')
    assert page.locator('.ca-candidate').count()==2
    assert page.locator('h3 b').count()==0
    page.locator('input').last.check()
    page.get_by_text("Simuler la fusion").click()
    page.get_by_text("Annuler").click()
    assert page.evaluate('calls.length')==0
    page.get_by_text('Simuler la fusion').click()
    page.get_by_text('Sauvegarder et fusionner').click()
    assert page.evaluate('JSON.parse(calls[0].data).Keep')=='bbbbbbbb'
    page.locator('#caHistoryLabel').click()
    page.get_by_text("Restaurer",exact=True).click()
    page.get_by_text("Confirmer la restauration").click()
    assert page.evaluate('calls.length')==2
    assert page.locator('.ca-candidate').count()==2
    page.set_viewport_size(dict(width=375,height=800))
    assert page.evaluate("document.body.scrollWidth <= window.innerWidth")
    assert not errors,errors
    browser.close()
    print('Dashboard OK')
