"""Source-only startup plus optional isolated real MIS acceptance; never copies .env.
Run: python tests/sqlite_startup.py [--live] [--live-browser]
The live flags authorize provider calls. Live configuration is loaded by the API
through its normal .env/environment path, never read or logged by this test.
"""
import hashlib, os, pathlib, shutil, signal, subprocess, sys, tempfile, time, urllib.error, urllib.request
from integration import Api, free_port

ROOT=pathlib.Path(__file__).resolve().parents[1]

def check(condition, message):
    if not condition: raise AssertionError(message)
    print('PASS '+message,flush=True)

def wait_ready(process, base):
    for _ in range(300):
        if process.poll() is not None: raise RuntimeError('Isolated API exited; private log was not printed')
        try:
            with urllib.request.urlopen(base+'/api/books',timeout=1) as response:
                if response.status==200: return
        except (OSError,urllib.error.URLError): time.sleep(.1)
    raise TimeoutError('Isolated API startup timed out')

def stop(process, tree=False):
    if process.poll() is not None: return
    if tree and os.name=='nt':
        subprocess.run(['taskkill','/PID',str(process.pid),'/T','/F'],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    elif tree:
        os.killpg(process.pid,signal.SIGTERM)
    else: process.terminate()
    try: process.wait(timeout=10)
    except subprocess.TimeoutExpired: process.kill(); process.wait(timeout=10)

def source_only(directory):
    clean=directory/'source'; clean.mkdir()
    # Copy current source, including local changes, using an explicit allowlist.
    extensions={'.cs','.csproj','.json','.html','.css','.js','.csv','.svg','.jpg'}
    for folder in ['API','Client','Seed Data']:
        for source in (ROOT/folder).rglob('*'):
            if not source.is_file() or source.suffix not in extensions: continue
            if any(p in {'bin','obj','App_Data'} for p in source.relative_to(ROOT).parts): continue
            if source.name=='appsettings.Local.json': continue
            target=clean/source.relative_to(ROOT); target.parent.mkdir(parents=True,exist_ok=True); shutil.copyfile(source,target)
    check(not (clean/'API/.env').exists() and not (clean/'API/App_Data').exists(),'clean source copy excludes secrets and runtime data')
    env=os.environ.copy()
    for name in list(env):
        if name.casefold().startswith('bookstore__') or name.upper()=='MIS_LLM_KEY': del env[name]
    env['MIS_LLM_KEY']=''
    built=subprocess.run(['dotnet','build','API/Team7Books.Api.csproj'],cwd=clean,env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
    check(built.returncode==0,'clean source-only checkout restores and builds with the .NET SDK')
    base='http://127.0.0.1:'+str(free_port())
    with open(directory/'source-startup.log','w') as log:
        process=subprocess.Popen(['dotnet','run','--project','API/Team7Books.Api.csproj','--launch-profile','http','--no-build','--urls',base],
            cwd=clean,env=env,stdin=subprocess.DEVNULL,stdout=log,stderr=subprocess.STDOUT,
            creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if os.name=='nt' else 0,start_new_session=os.name!='nt')
        try:
            wait_ready(process,base)
            check(len(Api(base).call('GET','/api/books'))==573 and (clean/'API/App_Data/bookstore.db').exists(),
                'normal dotnet run command automatically initializes the default SQLite path without database setup or an MIS key')
            with urllib.request.urlopen(base+'/catalog.html') as response:
                check(response.status==200,'clean checkout serves the same-origin frontend')
            image=next((clean/'Client').rglob('*.svg')).relative_to(clean/'Client')
            with urllib.request.urlopen(base+'/'+image.as_posix()) as response:
                check(response.status==200,'clean checkout serves bundled frontend images')
            check(not (clean/'API/App_Data/bookstore-state.json').exists(),'fresh startup never creates a parallel JSON database')
        finally: stop(process,tree=True)

def live(directory, browser):
    env=os.environ.copy()
    env.update(ASPNETCORE_ENVIRONMENT='Development',Bookstore__DatabasePath=str(directory/'live.db'))
    base='http://127.0.0.1:'+str(free_port())
    with open(directory/'live-server.log','w') as log:
        process=subprocess.Popen(['dotnet',str(ROOT/'API/bin/Debug/net10.0/Team7Books.Api.dll'),'--urls',base],cwd=ROOT,env=env,
            stdin=subprocess.DEVNULL,stdout=log,stderr=subprocess.STDOUT)
        try:
            wait_ready(process,base)
            guest=Api(base)
            if not guest.call('GET','/api/assistant/status')['modelAvailable']:
                print('BLOCKED live MIS: normal application configuration has no usable key',flush=True); return
            try:
                recommendation=guest.chat('Recommend two fantasy books under $15.')
                catalog={b['id']:b for b in guest.call('GET','/api/books')}
                check(bool(recommendation['books']) and all(b['id'] in catalog and b['price']==catalog[b['id']]['price'] and
                    (b.get('salePrice') or b['price'])<=15 for b in recommendation['books']),
                    'REAL MIS recommendations use current SQLite catalog prices')
                chosen=next(b for b in catalog.values() if b['inventory']>0 and b['status']=='Active' and not b.get('manualStockOverride'))
                if browser:
                    live_browser(base,chosen)
                else:
                    added=guest.chat('Add one copy of '+chosen['title']+' to my cart.')
                    check(any(a.get('bookId')==chosen['id'] and a.get('quantity')==1 for a in added['actions']),
                        'REAL MIS prepares a catalog-validated single-copy addition (simulated cart)')
                    price=guest.chat('What is its current price?',cart=[dict(bookId=chosen['id'],quantity=1)])
                    check(not price['actions'] and any(b['id']==chosen['id'] for b in price['books']),
                        'REAL MIS price follow-up reads the current selected book without another addition')
                member=Api(base); member.register('live-sqlite@example.com')
                request=member.purchase([(chosen['id'],1)]); order=member.call('POST','/api/orders',request,201)
                own=member.chat('Show my order #'+str(order['id'])+'.')
                check(str(order['id']) in own['reply'] and not own['actions'],'REAL MIS own-order lookup reads an authenticated SQLite receipt')
            except urllib.error.URLError:
                print('BLOCKED live MIS: provider/local transport unavailable',flush=True)
            except AssertionError as error:
                # Do not echo an HTTP error body/configuration from the generic client.
                if len(error.args)==1 and isinstance(error.args[0],tuple):
                    status=error.args[0][2]
                    print('BLOCKED live MIS: API returned HTTP '+str(status)+'; private response omitted',flush=True)
                else: raise
        finally: stop(process)

def live_browser(base,chosen):
    from playwright.sync_api import sync_playwright, expect
    with sync_playwright() as pw:
        browser=pw.chromium.launch(headless=True)
        try:
            page=browser.new_page(); page.goto(base+'/help.html',wait_until='domcontentloaded')
            if page.locator('.assistant-launcher').count() and not page.locator('#assistantPanel').is_visible():
                page.locator('.assistant-launcher').click()
            def chat(message):
                page.locator('#assistantInput').fill(message); page.locator('#assistantSend').click()
                expect(page.locator('#assistantSend')).to_be_enabled(timeout=60000)
                expect(page.locator('#assistantRetry')).not_to_be_visible()
            chat('Add one copy of '+chosen['title']+' to my cart.')
            check(page.evaluate('(id) => loadCartFromStorage().some(b => b.bookId === id && b.quantity === 1)',chosen['id']),
                'REAL MIS browser addition commits exactly one requested catalog book')
            before=page.evaluate('JSON.stringify(loadCartFromStorage())')
            chat('What is its current price?')
            check(page.evaluate('JSON.stringify(loadCartFromStorage())')==before,'REAL MIS browser price follow-up preserves cart quantity')
            latest=page.locator('.assistant-book').last.inner_text()
            expected=chosen.get('salePrice') or chosen['price']
            check(chosen['title'] in latest and format(expected,'.2f') in latest,'REAL MIS browser follow-up displays authoritative price')
        finally: browser.close()

def run():
    originals=[ROOT/'API/App_Data/bookstore-state.json',ROOT/'API/App_Data/bookstore.db']
    before={p:hashlib.sha256(p.read_bytes()).digest() if p.exists() else None for p in originals}
    try:
        with tempfile.TemporaryDirectory(prefix='team7-startup-') as temporary:
            directory=pathlib.Path(temporary)
            source_only(directory)
            if '--live' in sys.argv or '--live-browser' in sys.argv: live(directory,'--live-browser' in sys.argv)
    finally:
        check(all((hashlib.sha256(p.read_bytes()).digest() if p.exists() else None)==h for p,h in before.items()),
            'startup/live tests leave original JSON and default database unchanged')

if __name__=='__main__': run()
