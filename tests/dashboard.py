"""Exercise the embedded page in a local browser with synthetic records."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os

template=(Path(__file__).parents[1]/'src'/'dashboard.html').read_text(encoding="utf-8")
script="""
const member=(Id,Title)=>({Id,Title});
const a={Name:'Le voyage',Id:'aaaaaaaa',Members:[member(1,'Partie I'),member(2,'Partie II')]};
const b={Name:'Le voyage <b>bis</b>',Id:'bbbbbbbb',Members:[member(1,'Partie I'),member(3,'Partie III')]};
const group={Cards:[a,b],Kind:'Fusion',Stamp:'1234',Suggested:false,Review:'Noms différents'};
window.calls=[];
const state={Total:2,Groups:[group],Empty:[],History:[]};
window.ApiClient={getUrl:x=>x,ajax:async o=>{
 if(o.type=='GET')return state;
 calls.push(o);
 if(o.url.endsWith('ArchiveEmpty')){state.Empty=[];return {Completed:2};}
 if(o.url.endsWith('Batch')&&calls.length>1)return {Completed:1};
 if(o.url.endsWith('Batch')){
  state.Total=1;state.Groups=[];
  state.History=[{Name:'Le voyage',Id:'abcd',Created:new Date(),Status:'Fusionnée'}];
 }else{state.Total=2;state.Groups=[group];state.History[0].Status='Restaurée';}
 return {Success:true,Completed:1};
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
    assert page.locator('#caRun').is_disabled()
    assert page.locator('input[type=radio]:checked').count()==0
    page.locator('#caResults .ca-include input').check()
    assert page.locator('#caRun').is_disabled()
    assert page.locator('#caClear').is_enabled()
    assert 'Paire cochée' in page.locator('.ca-help').inner_text()
    page.locator('.ca-candidate h3').first.click()
    assert page.locator('#caRun').is_enabled()
    assert page.locator('input[type=radio]').first.is_checked()
    page.locator('#caResults .ca-include input').uncheck()
    assert page.locator('#caRun').is_disabled()
    page.get_by_text('Conserver la fiche 1').click()
    assert page.locator('#caResults .ca-include input').is_checked()
    page.get_by_text('Conserver la fiche 2').click()
    assert page.locator('input[type=radio]').last.is_checked()
    assert page.evaluate('calls.length')==0
    page.get_by_text('Sauvegarder et fusionner',exact=True).click()
    assert page.evaluate('JSON.parse(calls[0].data)[0].Keep')=='bbbbbbbb'
    page.locator('#caHistoryLabel').click()
    page.get_by_text("Restaurer",exact=True).click()
    page.get_by_text("Confirmer la restauration").click()
    assert page.evaluate('calls.length')==2
    assert page.locator('.ca-candidate').count()==2
    page.set_viewport_size(dict(width=375,height=800))
    assert page.evaluate("document.body.scrollWidth <= window.innerWidth")
    page.evaluate("""() => {
        group.Suggested=true;group.Review=null;group.Prepared=true;
        document.querySelector('#caPage').dispatchEvent(new Event('pageshow'));
    }""")
    assert page.locator('#caRun').is_enabled()
    page.locator('#caClear').click()
    assert page.locator('#caRun').is_disabled()
    page.locator('#caResults .ca-include input').check()
    page.locator('#caRun').click()
    assert page.evaluate('calls.length')==3
    assert page.evaluate('JSON.parse(calls[2].data)[0].Keep')=='aaaaaaaa'
    page.evaluate("""() => {
        state.Groups.push({...group,Stamp:'other',Suggested:false,Review:'Ordre différent'});
        document.querySelector('#caPage').dispatchEvent(new Event('pageshow'));
    }""")
    page.locator('#caResults .ca-include input').last.check()
    assert page.locator('#caRun').is_disabled()
    assert page.evaluate('calls.length')==3
    page.locator('.ca-candidate h3').last.click()
    assert page.locator('#caRun').is_enabled()
    assert page.locator('#caResults .ca-include input:checked').count()==2
    assert page.evaluate("document.body.scrollWidth <= window.innerWidth")
    assert page.locator('#caFilters').is_hidden()
    page.evaluate("""() => {
        state.Groups[1].Kind='Identiques';state.Groups[1].Suggested=true;
        state.Groups[1].Cards=[{...a,Id:'cccccccc'},{...b,Id:'dddddddd'}];
        document.querySelector('#caPage').dispatchEvent(new Event('pageshow'));
    }""")
    assert page.locator('#caFilters').is_visible()
    assert 'Toutes' not in page.locator('#caNav').inner_text()
    page.get_by_text('Identiques (1)').click()
    assert page.locator('#caResults .ca-include input:checked').count()==1
    assert page.locator('#caChoices li').count()==2
    page.get_by_text('Identiques (1)').click()
    assert page.locator('#caResults .ca-include input:checked').count()==2
    page.get_by_text('Fusion (1)').click()
    assert page.evaluate('calls.length')==3
    assert 'fusionner' in page.locator('#caRun').inner_text()
    page.locator('#caRun').click()
    assert page.evaluate('calls.length')==4
    assert page.evaluate('JSON.parse(calls[3].data).map(c=>c.Keep)')==['aaaaaaaa','cccccccc']
    page.evaluate("""() => {
        state.Groups=[];state.Empty=[{Name:'A',Id:'1',Stamp:'a'},{Name:'B',Id:'2',Stamp:'b'},{Name:'C',Id:'3',Block:'Protected'}];
        document.querySelector('#caPage').dispatchEvent(new Event('pageshow'));
    }""")
    assert page.locator('#caRemove').is_disabled()
    page.locator('#caAllEmpty').check()
    assert page.locator('#caEmpty input:checked').count()==2
    assert page.locator('#caEmpty input').last.is_disabled()
    page.locator('#caRemove').click()
    page.get_by_text('Annuler',exact=True).click()
    assert page.evaluate('calls.length')==4
    page.locator('#caRemove').click()
    page.get_by_text('Confirmer le retrait').click()
    assert page.evaluate('JSON.parse(calls[4].data).map(c=>c.Id)')==['1','2']
    assert not errors,errors
    browser.close()
    print('Dashboard OK')
