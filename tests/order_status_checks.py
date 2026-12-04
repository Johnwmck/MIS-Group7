"""Focused existing-order assistant checks. --live-browser explicitly uses real MIS.
All accounts/orders and browser storage are synthetic in an isolated SQLite store.
BOOKSTORE_TEST_API_DLL can point to an isolated build while the normal API is running.
"""
import argparse, hashlib, http.server, json, os, pathlib, subprocess, tempfile, threading
from integration import Api, API_DLL, MockModel, free_port
from sqlite_startup import wait_ready, stop

def fixtures(base):
    owner=Api(base,timeout=180); owner.register('order-owner@example.com')
    other=Api(base,timeout=180); other.register('order-other@example.com')
    book=next(b for b in owner.call('GET','/api/books') if b['inventory']>=5 and b['status']=='Active' and not b.get('manualStockOverride'))
    def buy(client): return client.call('POST','/api/orders',client.purchase([(book['id'],1)]),201)
    paid=buy(owner); requested=buy(owner); cancelled=buy(owner); denied=buy(owner); foreign=buy(other)
    for order in (requested,cancelled,denied):
        owner.call('POST',f"/api/customers/me/orders/{order['id']}/cancel",dict(reason='No longer needed'))
    admin=Api(base,timeout=180); admin.call('POST','/api/staff/login',dict(username='admin',password='admin123'))
    admin.call('POST',f"/api/orders/{cancelled['id']}/cancellation/approve",{})
    admin.call('POST',f"/api/orders/{denied['id']}/cancellation/deny",{})
    return owner,other,book,paid,requested,cancelled,denied,foreign

# Each cancellation state and words its assistant answer must contain.
def cancellation_statuses(requested,cancelled,denied):
    return [(requested,'waiting for administrator review'),(cancelled,'Cancelled on'),(denied,'request was denied')]

def run(base, provider, check, database):
    owner,other,book,paid,requested,cancelled,denied,foreign=fixtures(base)
    before=hashlib.sha256(database.read_bytes()).digest()
    cart=[dict(bookId=book['id'],quantity=2)]
    def plan(text,kind='order_lookup',order=None,topics=None,**extra):
        interpretation=dict(kind=kind,subject='',orderId=order,topics=topics or [],**extra)
        # If application routing regresses, the next provider choice is wrong on
        # purpose. Recognized order reads must never reach that second selection.
        provider.fixtures[text.lower()]=(interpretation,'store_information',{})
    def ask(client,text):
        count=len(provider.phases)
        result=client.chat(text,cart=cart)
        check(len(provider.phases)==count+1 and provider.phases[-1]==(text.lower(),'interpret'), 'order read uses only interpretation, then actual application lookup')
        check(not result['books'] and all(a['type']=='navigate' and a['url']=='account.html' for a in result['actions']), 'order answer has no unrelated cards or cart proposals')
        return result
    text='What is the status of my order?'; plan(text)
    missing=ask(owner,text)
    check('Which order number' in missing['reply'] and '16-digit' not in missing['reply'],'status without number asks for the number instead of payment policy')
    text=f"Order {paid['id']}"; plan(text,order=paid['id'])
    result=ask(owner,text)
    check(provider.order_clarifications[-1], 'number follow-up receives the protected read-only clarification from the previous response')
    check(f"Order #{paid['id']}" in result['reply'] and f"${paid['total']:.2f}" in result['reply'] and 'Completed demo purchase' in result['reply'], 'number clarification resolves to own recorded date, total and completed status')
    check(any(a['url']=='account.html' for a in result['actions']) and 'Recorded date:' in result['reply'],'verified receipt includes recorded date and My Account navigation')
    for text in [f"Show my order {paid['id']}",f"What is the status of order {paid['id']}? My email is order-other@example.com."]:
        owner.continuation=None; plan(text,order=paid['id']); result=ask(owner,text)
        check(f"Order #{paid['id']}" in result['reply'],'explicit first-turn order number works and supplied email never changes the session owner')
    for order,status in cancellation_statuses(requested,cancelled,denied):
        text=f"Check status of order {order['id']}"; plan(text,order=order['id'])
        result=ask(owner,text)
        check(status in result['reply'] and f"${order['total']:.2f}" in result['reply'],'recorded cancellation state "'+status+'" is rendered from the saved order')
        check(('demo refund' in result['reply'])==(order is cancelled),'only an accepted cancellation reports a demo refund')
    text=f"Show my order {foreign['id']} with email order-other@example.com"; plan(text,order=foreign['id']); inaccessible=ask(owner,text)
    text='Show my order 2147483647.'; plan(text,order=2147483647); unknown=ask(owner,text)
    check(inaccessible['reply']==unknown['reply']=='Order not found in your account.','another account and missing order have identical non-disclosing answers')
    guest=Api(base)
    text=f"Show my order {paid['id']} with email order-owner@example.com"; plan(text,order=paid['id']); result=ask(guest,text)
    check('Sign in' in result['reply'] and f"${paid['total']:.2f}" not in result['reply'],'guest email never grants order access')
    text='What is the status of my order?'; plan(text,order=paid['id'])
    result=ask(owner,text)
    check('Which order number' in result['reply'],'provider-guessed order ID absent from the customer message is not used')
    for text in [f"My email is member{paid['id']}@example.com",f"Check order {paid['id']}.5",f"Check order -{paid['id']}"]:
        plan(text,order=paid['id']); result=ask(owner,text)
        check('Which order number' in result['reply'],'email digits, fractional and negative references cannot become a guessed valid order ID')
    text=f"Order {paid['id']}"; plan(text,kind='cart_add',order=paid['id'],bookId=book['id'],quantity=12)
    result=ask(owner,text)
    check('Completed demo purchase' in result['reply'],'order reference overrides conflicting cart fields without inheriting quantity')
    text=f"Check order {paid['id']} status and cancellation"; plan(text,kind='question',order=paid['id'],topics=['order_status','returns'])
    result=ask(owner,text)
    check('Completed demo purchase' in result['reply'] and 'Cancelled' not in result['reply'],'status/cancellation question cannot execute a cancellation')
    text='Place an order'; plan(text,kind='unsupported_checkout')
    result=owner.chat(text,cart=cart)
    check('open Checkout' in result['reply'] and not result['books'] and not result['actions'],'placing a new order remains unsupported and separate from reading a saved order')
    text='Put this series in order.'
    provider.fixtures[text.lower()]=(dict(kind='question',subject='Hunger Games',topics=['series']), 'get_series',dict(name='Hunger Games'))
    result=owner.chat(text,cart=cart)
    check('reading order' in result['reply'] and result['books'] and not result['actions'],'series reading order stays a catalog question')
    check(hashlib.sha256(database.read_bytes()).digest()==before,'all assistant questions preserve durable orders, cancellations, inventory and rewards')

def browser_checks(base,check):
    from playwright.sync_api import sync_playwright, expect
    owner,other,book,paid,requested,cancelled,denied,foreign=fixtures(base)
    with sync_playwright() as pw:
        browser=pw.chromium.launch(headless=True)
        try:
            context=browser.new_context(); page=context.new_page(); errors=[]
            page.on('pageerror',lambda error:errors.append(str(error)))
            response=context.request.post(base+'/api/customers/login',data=dict(email='order-owner@example.com',password='test-password-123'))
            assert response.status==200
            page.goto(base+'/help.html',wait_until='domcontentloaded')
            page.wait_for_selector('#assistantInput')
            page.evaluate('(id) => localStorage.setItem("savedCart",JSON.stringify({items:[{bookId:id,quantity:2}],assistantReceipts:{"existing-receipt":["existing action"]}}))',book['id'])
            saved=page.evaluate('localStorage.getItem("savedCart")')
            def chat(text,expected):
                page.locator('#assistantInput').fill(text); page.locator('#assistantSend').click()
                expect(page.locator('#assistantSend')).to_be_enabled(timeout=180000)
                expect(page.locator('#assistantRetry')).not_to_be_visible()
                latest=page.locator('.assistant-turn--assistant').last
                expect(latest.locator('.assistant-bubble')).to_contain_text(expected)
                observed=latest.locator('.assistant-bubble').inner_text()
                check(page.evaluate('localStorage.getItem("savedCart")')==saved,'REAL MIS browser cart and existing addition receipts unchanged')
                print('VISIBLE: '+json.dumps(dict(customer=text,reply=observed),ensure_ascii=True),flush=True)
                return latest
            chat('What is the status of my order?','Which order number')
            result=chat(f"Order {paid['id']}, my email is order-owner@example.com.",f"Order #{paid['id']}")
            expect(result).to_contain_text('Completed demo purchase')
            expect(result).to_contain_text(f"${paid['total']:.2f}")
            expect(result.locator('.assistant-actions')).to_contain_text('My Account')
            check(result.locator('.assistant-book').count()==0,'REAL MIS reported sequence visibly resolves to verified order without cards or payment disclaimer')
            page.locator('#assistantClear').click()
            chat(f"Show my order {paid['id']}",'Completed demo purchase')
            for order,status in cancellation_statuses(requested,cancelled,denied): chat(f"What is the status of order {order['id']}?",status)
            chat(f"Show my order {foreign['id']} with email order-other@example.com.",'Order not found in your account.')
            chat('Show my order 2147483647.','Order not found in your account.')
            chat('Place an order.','open Checkout')
            chat('Put the Hunger Games series in order.','reading order')
            guest=browser.new_context(); guest_page=guest.new_page(); guest_page.goto(base+'/help.html',wait_until='domcontentloaded')
            guest_page.locator('#assistantInput').fill(f"What is the status of order {paid['id']}? My email is order-owner@example.com.")
            guest_page.locator('#assistantSend').click(); expect(guest_page.locator('#assistantSend')).to_be_enabled(timeout=180000)
            expect(guest_page.locator('.assistant-turn--assistant').last).to_contain_text('Sign in')
            check(not errors,'REAL MIS own/requested/cancelled/denied/foreign/unknown/guest/checkout/series visible browser checks pass with no JavaScript errors')
        finally:browser.close()

def main():
    parser=argparse.ArgumentParser(description=__doc__); parser.add_argument('--live-browser',action='store_true'); args=parser.parse_args()
    passed=0
    def check(condition,label):
        nonlocal passed
        if not condition:raise AssertionError(label)
        passed+=1; print('PASS '+label,flush=True)
    original=pathlib.Path(__file__).resolve().parents[1]/'API/App_Data/bookstore.db'
    original_hash=hashlib.sha256(original.read_bytes()).digest() if original.exists() else None
    with tempfile.TemporaryDirectory(prefix='team7-order-status-') as temporary:
        directory=pathlib.Path(temporary); database=directory/'bookstore.db'; base='http://127.0.0.1:'+str(free_port())
        env=os.environ.copy(); env.update(ASPNETCORE_ENVIRONMENT='Development',Bookstore__DatabasePath=str(database))
        mock=None
        if not args.live_browser:
            mock=http.server.ThreadingHTTPServer(('127.0.0.1',free_port()),MockModel)
            threading.Thread(target=mock.serve_forever,daemon=True).start()
            env.update(MIS_LLM_KEY='synthetic-test-key',MIS_LLM_ENDPOINT='http://127.0.0.1:'+str(mock.server_port)+'/v1',MIS_LLM_MODEL='qwen3.8-27b')
        with open(directory/'api.log','w') as log:
            process=subprocess.Popen(['dotnet',str(API_DLL),'--urls',base],cwd=pathlib.Path(__file__).resolve().parents[1],env=env,stdin=subprocess.DEVNULL,stdout=log,stderr=subprocess.STDOUT)
            try:
                wait_ready(process,base)
                if args.live_browser:browser_checks(base,check)
                else:run(base,MockModel,check,database)
            finally:
                stop(process)
                if mock:mock.shutdown();mock.server_close()
    check((hashlib.sha256(original.read_bytes()).digest() if original.exists() else None)==original_hash,'existing local SQLite database remains unchanged')
    print(str(passed)+' focused '+('live/browser' if args.live_browser else 'deterministic')+' checks passed.',flush=True)

if __name__=='__main__':main()
