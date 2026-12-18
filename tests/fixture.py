"""Only run on the isolated Docker fixture. All media and credentials are synthetic."""
import json, sys, time
from urllib.request import Request, urlopen
from urllib.error import HTTPError

url = 'http://jf-collections-lab:8096'
headers = {'Authorization':'MediaBrowser Client="test", Device="test", DeviceId="demo", Version="1.0"',
           'Content-Type':'application/json'}
def req(path,body=None,expected=None):
    try:
        with urlopen(Request(url+path,headers=headers,data=json.dumps(body).encode() if body is not None else None),timeout=45) as response:
            data=response.read()
            if expected: raise AssertionError('Expected rejection on '+path)
            return json.loads(data) if data else None
    except HTTPError as error:
        if expected and error.code in expected: return
        print(error.code,path.split('?')[0],error.read()[:180])
        raise

for _ in range(30):
    try:
        info=req('/System/Info/Public')
        if isinstance(info,dict) and isinstance(info.get("StartupWizardCompleted"),bool):
            break
    except (OSError,ValueError):
        pass
    time.sleep(1)
else:
    raise TimeoutError("Jellyfin startup timed out")
if not info["StartupWizardCompleted"]:
    req('/Startup/Configuration',dict(UICulture="fr",MetadataCountryCode="FR",PreferredMetadataLanguage="fr"))
    req('/Startup/User')
    req('/Startup/User',dict(Name='Demo',Password='local-fixture-123'))
    req('/Startup/Complete',{})
req('/CollectionsAudit',expected=(401,403))
auth=req('/Users/AuthenticateByName',dict(Username='Demo',Pw='local-fixture-123'))
headers['Authorization']+=', Token="'+auth['AccessToken']+'"'
print('Dashboard',req('/CollectionsAudit')["Total"])
if not any(x['Name']=='movies' for x in req('/Library/VirtualFolders')):
    req('/Library/VirtualFolders?name=movies&collectionType=movies&refreshLibrary=false&paths=/samples',{'LibraryOptions':{'EnableRealtimeMonitor':False,'EnableInternetProviders':False,'PathInfos':[{'Path':'/samples'}]}})
    req('/Library/Refresh',{})
def items(t):
    return req('/Items?Recursive=true&CollapseBoxSetItems=false&Fields=Path,ProviderIds&IncludeItemTypes='+t)['Items']
for _ in range(30):
    movies=sorted(items('Movie'),key=lambda a:a['Name'])
    if len(movies)==3:
        break
    time.sleep(1)
assert len(movies)==3
if not items('BoxSet'):
    for _ in range(60):
        if not any(t['Key']=='RefreshLibrary' and t['State']!='Idle' for t in req('/ScheduledTasks')):break
        time.sleep(1)
    for name,ids in [('LotA',movies[:2]),('LotB',movies[1:])]:
        uid=req('/Collections?Name='+name+'&Ids='+','.join(x['Id'] for x in ids),{})['Id']
        time.sleep(1)
        row=req('/Items/'+uid+'?UserId='+auth['User']['Id'])
        row['ProviderIds']={'Tmdb':'991234567'}
        req('/Items/'+uid,row)
    time.sleep(1)
print('boxes',[(r['Name'],r['Path'],r['ProviderIds']) for r in items('BoxSet')])
view=req('/CollectionsAudit')
print('audit',view)
def names(group):
    return {c['Name']:sorted(m['Title'] for m in c['Members']) for c in group['Cards']}
if 'restore' in sys.argv:
    uid=view["History"][0]["Id"]
    print(req('/CollectionsAudit/Restore/'+uid,{}))
if 'merge' in sys.argv:
    group=view['Groups'][0]
    a,b=group['Cards']
    choice=dict(Keep=a['Id'],Archive=b['Id'],Stamp=group['Stamp'])
    req('/CollectionsAudit/Merge',dict(choice, Stamp='expired'), (409,))
    result=req('/CollectionsAudit/Merge',choice)
    print(result)
    current=req('/CollectionsAudit')
    assert current['Total']==1 and not current['Groups']
    assert len(items('Movie'))==3
    assert len(req('/Items?Recursive=true&ParentId='+a['Id'])['Items'])==3
    print(req('/CollectionsAudit/Restore/'+result['Backup'],{}))
    restored=req('/CollectionsAudit')
    assert restored['Total']==2 and names(restored['Groups'][0])==names(group)
    assert len(items('Movie'))==3
    print('Round trip OK')
if 'permissions' in sys.argv:
    import copy
    admin=copy.deepcopy(headers)
    if not any(u['Name']=='Viewer' for u in req('/Users')):
        req('/Users/New',{'Name':'Viewer','Password':'fixture-viewer-456'})
    viewer=req('/Users/AuthenticateByName',dict(Username='Viewer',Pw='fixture-viewer-456'))
    headers['Authorization']=headers['Authorization'].split(', Token=')[0]+', Token="'+viewer['AccessToken']+'"'
    req('/CollectionsAudit',expected=(403,))
    req('/CollectionsAudit/Merge',{},(403,))
    req('/CollectionsAudit/Batch',[],(403,))
    req('/CollectionsAudit/ArchiveEmpty',[],(403,))
    req('/CollectionsAudit/Restore/00000000000000000000000000000000',{},(403,))
    headers=admin
    with urlopen(Request(url+'/web/ConfigurationPage?name=collectionsAudit',headers=headers)) as response:
        assert b'caRemove' in response.read()
    print('Access control and HTML resource OK')
if 'matrix' in sys.argv:
    task=next(row for row in req('/ScheduledTasks') if row.get('Key')=='CollectionsAuditReadOnly')
    assert task["Triggers"][0]["Type"]=="DailyTrigger"
    print("Daily task registered")
    def modify(box,ids,method):
        path='/Collections/'+box+'/Items?Ids='+','.join(ids)
        with urlopen(Request(url+path,headers=headers,method=method)) as r:assert r.status==204
    def members(uid):
        return {r['Id'] for r in req('/Items?Recursive=true&ParentId='+uid)['Items']}
    first,second=[row['Id'] for row in items('BoxSet')]
    ids=[m['Id'] for m in movies]
    for i,scenario in enumerate(['Identiques','Inclusion','Fusion']):
        for box,desired in [(first,set(ids[:2])),(second,set([ids[:2],ids[:1],ids[1:]][i]))]:
            missing=desired-members(box)
            if missing:modify(box,missing,'POST')
            extra=members(box)-desired
            if extra:modify(box,extra,'DELETE')
        time.sleep(1.5)  # let Jellyfin persist collection.xml after fixture setup
        snapshot=req('/CollectionsAudit')['Groups'][0]
        assert snapshot['Kind']==scenario,snapshot['Kind']
        command=dict(Keep=second,Archive=first,Stamp=snapshot['Stamp'])
        response=req('/CollectionsAudit/Merge',command)
        req('/CollectionsAudit/Merge',command,(409,))
        assert len(items('BoxSet'))==1
        assert members(second)==set(ids[:2] if i!=2 else ids)
        req('/CollectionsAudit/Restore/'+response['Backup'],{})
        req('/CollectionsAudit/Restore/'+response['Backup'],{},(409,))
        assert names(req('/CollectionsAudit')['Groups'][0])==names(snapshot)
        assert len(items('Movie'))==3
        print(scenario,'OK')
if 'batch' in sys.argv:
    route='/CollectionsAudit'
    for k in range(2):
        for j in range(2):
            name=f'Batch{k}-{j}'
            nameid=req('/Collections?Name='+name+'&Ids='+','.join(m['Id'] for m in movies[:2]),{})['Id']
            time.sleep(1)
            item=req('/Items/'+nameid+'?UserId='+auth['User']['Id'])
            item['ProviderIds']={'Tmdb':str(991234568+k)}
            if k==0:item['Name']='Common title'
            req('/Items/'+nameid,item)
    time.sleep(2)
    pairs=[g for g in req(route)['Groups'] if g['Cards'][0]['Tmdb']!='991234567']
    assert len(pairs)==2
    print([(g['Suggested'],g.get('Review')) for g in pairs])
    assert not next(g for g in pairs if g['Cards'][0]['Tmdb']=='991234569')['Suggested']
    task=next(row for row in req('/ScheduledTasks') if row['Key']=='CollectionsAuditReadOnly')
    req('/ScheduledTasks/Running/'+task['Id'],{})
    for _ in range(30):
        time.sleep(1)
        if req(route).get('PreparedAt'):break
    snap=req(route)
    assert snap['PreparedAt'] and snap['Total']==6
    ready=[g for g in snap['Groups'] if g['Cards'][0]['Tmdb']!='991234567']
    assert any(g['Prepared'] for g in ready),ready
    choices=[dict(Keep=g['Cards'][0]['Id'],Archive=g['Cards'][1]['Id'],Stamp=g['Stamp']) for g in ready]
    req(route+'/Batch',[choices[0],choices[0]],(409,))
    req(route+'/Batch',[choices[0],dict(choices[1],Stamp='expired')],(409,))
    assert req(route)['Total']==6 and len(req(route)['History'])==len(snap['History'])
    assert req(route+'/Batch',choices)['Completed']==2
    merged=req(route)
    assert merged['Total']==4 and len(merged['History'])==len(snap['History'])+2
    for op in merged['History'][:2]:req(route+'/Restore/'+op['Id'],{})
    restored=req(route)
    assert restored['Total']==6 and len(items('Movie'))==3
    assert not any(g['Suggested'] for g in restored['Groups'])
    print('Daily selection, stale batch, two merges and both restores OK')
if 'empty' in sys.argv:
    for name in ['EmptyA','EmptyB']:
        req('/Collections?Name='+name,{})
    time.sleep(2)
    for i,b in enumerate(req('/CollectionsAudit')['Empty']):
        uid=b['Id']
        item=req('/Items/'+uid+'?UserId='+auth['User']['Id'])
        item['ProviderIds']={'Tmdb':str(991234580+i)}
        req('/Items/'+uid,item)
    time.sleep(2)
    print(req('/CollectionsAudit')['Empty'])
    route='/CollectionsAudit'
    before=req(route)
    selected=[dict(Id=b['Id'],Stamp=b['Stamp']) for b in before['Empty']]
    assert len(selected)==2
    endpoint=route+'/ArchiveEmpty'
    req(endpoint,[selected[0],selected[0]],(409,))
    req(endpoint,[selected[0],dict(selected[1],Stamp='expired')],(409,))
    card=before['Groups'][0]['Cards'][0]
    req(endpoint,[selected[0],dict(Id=card['Id'],Stamp=card['Stamp'])],(409,))
    assert len(req(route)['Empty'])==2
    assert req(endpoint,selected)['Completed']==2
    after=req(route)
    assert not after['Empty'] and after['Total']==before['Total']-2
    for op in after['History'][:2]:
        assert op['Empty']
        req(route+'/Restore/'+op['Id'],{})
    assert sorted(x['Id'] for x in req(route)['Empty'])==sorted(x['Id'] for x in selected)
    assert len(items('Movie'))==3
    # Replaying completed restores must not create duplicate collections.
    for op in after['History'][:2]:
        req(route+'/Restore/'+op['Id'], {}, (409,))
    restored = req(route)
    assert restored['Total'] == before['Total']
    assert sorted(x['Id'] for x in restored['Empty']) == sorted(x['Id'] for x in selected)
    assert len(items('Movie')) == 3
    print('Empty batch and restore OK')
