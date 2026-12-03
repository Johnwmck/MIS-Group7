"""Browser races with simulated session/model/catalog responses; no live MIS calls."""
import os, pathlib
from playwright.sync_api import sync_playwright
ROOT=pathlib.Path(__file__).resolve().parents[1]
def run(base, check):
    with sync_playwright() as pw:
        opts={'executable_path':os.environ['PLAYWRIGHT_EXECUTABLE_PATH']} if os.getenv('PLAYWRIGHT_EXECUTABLE_PATH') else {'channel':os.environ['PLAYWRIGHT_CHANNEL']} if os.getenv('PLAYWRIGHT_CHANNEL') else {}
        browser=pw.chromium.launch(headless=True,**opts)
        context=browser.new_context()
        context.route('**/race-test',lambda r:r.fulfill(body='<html><body></body></html>',content_type='text/html'))
        context.route('**/api/session-context',lambda r:r.fulfill(json={'context':'A'}))
        context.route('**/api/assistant/status',lambda r:r.fulfill(json={}))
        pages=[context.new_page(),context.new_page()]
        for p in pages:
            p.goto(base+'/race-test')
            p.add_script_tag(content="function isBookOutOfStock(){return false;} let release; async function loadBooksFromApi(){return new Promise(r=>release=()=>r([{id:1,title:'Test',status:'Active',inventory:100}]))}")
            for script in ['cart-state.js','assistant.js']: p.add_script_tag(path=str(ROOT/'Client/scripts'/script))
            p.wait_for_function("sessionStorage.getItem('assistantServerContext')==='A'")
        p,q=pages
        p.evaluate("saveCartToStorage([{bookId:1,quantity:2}])")
        for label in ['account A to B','logout']:
            for page in pages: page.evaluate("sessionStorage.setItem('assistantHistory','private');sessionStorage.setItem('assistantPending','private')")
            p.evaluate("localStorage.setItem('accountChanged',crypto.randomUUID());window.dispatchEvent(new Event('accountidentitychanged'))")
            q.wait_for_function("!sessionStorage.getItem('assistantHistory') && !sessionStorage.getItem('assistantPending')")
            check(p.evaluate("!sessionStorage.getItem('assistantHistory') && loadCartFromStorage()[0].quantity===2"),'two tabs '+label+' clears private state and preserves cart')
        p.evaluate("window.ctrl=new AbortController();window.result=null;applyAssistantCartActions([{bookId:1,quantity:1}],'cancel',{signal:ctrl.signal}).then(r=>result=r).catch(e=>result=e.name);void 0")
        p.wait_for_function('typeof release === "function"');p.evaluate('ctrl.abort();release();release=null');p.wait_for_function('result!==null')
        check(p.evaluate("result==='AbortError' && loadCartFromStorage()[0].quantity===2 && !JSON.parse(localStorage.savedCart).assistantReceipts.cancel"),'cancel during catalog validation leaves cart and receipt unchanged')
        p.evaluate("result=null;applyAssistantCartActions([{bookId:1,quantity:1}],'cancel').then(r=>result=r);void 0");p.wait_for_function('typeof release === "function"');p.evaluate('release();release=null');p.wait_for_function('result!==null')
        p.evaluate("applyAssistantCartActions([{bookId:1,quantity:1}],'cancel')")
        check(p.evaluate('loadCartFromStorage()[0].quantity===3'),'retry commits once and receipt prevents duplicates')
        p.evaluate("window.valid=true;result=null;applyAssistantCartActions([{bookId:1,quantity:1}],'identity',{valid:()=>valid}).then(r=>result=r).catch(e=>result=e.name);void 0")
        p.wait_for_function('typeof release === "function"');p.evaluate('valid=false;release();release=null');p.wait_for_function('result!==null')
        check(p.evaluate("result==='AbortError' && loadCartFromStorage()[0].quantity===3 && !JSON.parse(localStorage.savedCart).assistantReceipts.identity"),'identity change during catalog validation prevents write')
        p.evaluate("ctrl=new AbortController();result=null;window.addEventListener('cartchanged',()=>ctrl.abort(),{once:true});applyAssistantCartActions([{bookId:1,quantity:1}],'committed',{signal:ctrl.signal}).then(r=>result=r).catch(e=>result=e.name);void 0")
        p.wait_for_function('typeof release === "function"');p.evaluate('release();release=null');p.wait_for_function('result!==null')
        check(p.evaluate("Array.isArray(result) && loadCartFromStorage()[0].quantity===4 && !!JSON.parse(localStorage.savedCart).assistantReceipts.committed"),'cancellation after commit reports actual result and preserves receipt')
        p.evaluate("saveAssistantHistory([{role:'user',content:'same account'}])")
        check(p.evaluate("loadAssistantHistory()[0].content==='same account'"),'same-context transcript restoration preserves conversation')
        for action,label in [("ctrl.abort()",'cancel before model completion'),("invalidateAssistant()",'identity change during model work'),("document.querySelector('#assistantClear').click()",'clear pending conversation')]:
            p.evaluate("getAssistantResponse=()=>new Promise(r=>window.modelRelease=r);sendAssistantMessage('test');void 0")
            p.wait_for_function('typeof window.modelRelease === "function"')
            p.evaluate("window.ctrl=assistantState.controller;"+action+";modelRelease({reply:'late',actions:[]});delete window.modelRelease")
            p.wait_for_timeout(50)
            check(p.evaluate("!assistantState.history.some(t=>t.content==='late')"),label+' suppresses late response')
        p.evaluate("""() => {
            window.savedSessionValidation = validateAssistantSession;
            validateAssistantSession = () => new Promise(resolve => { window.finishSessionCheck = resolve; });
            sendAssistantMessage('discard this before any model work');
        }""")
        p.wait_for_function("typeof window.finishSessionCheck === 'function'")
        p.locator('#assistantClear').evaluate('button => button.click()')
        p.evaluate("finishSessionCheck('A'); validateAssistantSession=savedSessionValidation; void 0")
        check(p.evaluate("""!assistantState.busy && !assistantState.history.some(t =>
            t.content === 'discard this before any model work') && !assistantState.send.disabled"""),
            'clear during initial identity validation discards a queued assistant request')
        p.evaluate("sessionStorage.setItem('assistantServerContext','old');sessionStorage.setItem('assistantHistory','private')")
        p.evaluate('validateAssistantSession()')
        check(p.evaluate("!sessionStorage.getItem('assistantHistory')"),'server session invalidation clears private state')
        p.evaluate("sendAssistantMessage('   ');void 0")
        check(p.evaluate('!assistantState.send.disabled'),'blank assistant submission leaves Send enabled')
        p.evaluate("window.waiters=[];loadBooksFromApi=()=>new Promise(r=>waiters.push(()=>r([{id:1,title:'Test',status:'Active',inventory:100}])));saveCartToStorage([{bookId:1,quantity:1}]);window.manual=incrementCartQuantity(1,1);void 0")
        p.evaluate("window.assistant=applyAssistantCartActions([{bookId:1,quantity:1}],'overlap');void 0")
        p.wait_for_function('waiters.length===2');p.evaluate('waiters[1]()');p.evaluate('assistant');p.evaluate('waiters[0]()');p.evaluate('manual')
        check(p.evaluate('loadCartFromStorage()[0].quantity===3'),'delayed manual increment preserves assistant addition')
        p.evaluate("waiters=[];window.one=incrementCartQuantity(1,1);window.two=incrementCartQuantity(1,1);void 0")
        p.wait_for_function('waiters.length===2');p.evaluate('waiters.forEach(r=>r())');p.evaluate('Promise.all([one,two])')
        check(p.evaluate('loadCartFromStorage()[0].quantity===5'),'overlapping manual increments both survive')
        for raw in ['{','null','"text"','42','{}','{"items":[{"bookId":-1,"quantity":2}]}']:
            p.evaluate('(raw)=>localStorage.setItem("savedCart",raw)',raw)
            check(p.evaluate('loadCartFromStorage().length===0'),'invalid cart storage recovered: '+raw)
        p.evaluate("localStorage.setItem('savedCart',JSON.stringify({items:[{bookId:1,quantity:2},{bookId:2,quantity:-1}],assistantReceipts:{safe:['Added']}}))")
        check(p.evaluate("loadCartFromStorage().length===1 && readCartEnvelope().assistantReceipts.safe[0]==='Added'"),'recoverable cart selections and receipts retained')
        p.add_script_tag(path=str(ROOT/'Client/scripts/checkout-state.js'))
        p.evaluate("sessionStorage.setItem('checkoutState','null');sessionStorage.setItem('pendingPurchase',JSON.stringify({request:{requestKey:'12345678-1234-1234-1234-123456789012',items:[{bookId:1,quantity:1}]},mode:'cart'}))")
        check(p.evaluate("loadCheckoutState()===null && readPendingPurchase().request.requestKey==='12345678-1234-1234-1234-123456789012'"),'invalid checkout selection preserves pending purchase key')
        p.evaluate("loadBooksFromApi=async()=>[{id:1,title:'Test',status:'Active',inventory:2}];saveCartToStorage([{bookId:1,quantity:2}])")
        check(bool(p.evaluate('incrementCartQuantity(1,1)')) and p.evaluate('loadCartFromStorage()[0].quantity===2'),'stock limit rejects increment without cart changes')
        p.evaluate("saveCartToStorage([{bookId:1,quantity:5}])");p.evaluate('subtractPurchasedCartItems([{bookId:1,quantity:2}])')
        check(p.evaluate('loadCartFromStorage()[0].quantity===3'),'purchase cleanup retains additional copies')
        p.evaluate("window.realSet=Storage.prototype.setItem;Storage.prototype.setItem=function(){throw new Error('quota')};void 0")
        check(p.evaluate("(()=>{try{saveCartToStorage([]);return false}catch(e){return true}})()"),'storage write failure is explicit')
        p.evaluate('Storage.prototype.setItem=realSet;void 0')
        p.add_script_tag(path=str(ROOT/'Client/scripts/book-utils.js'))
        payload='A & B <tag> "quoted" <img src=x onerror="window.payloadRan=true">'
        p.evaluate('(title)=>{document.body.insertAdjacentHTML("beforeend", "<div id=titleTest>"+escapeBookHtml(title)+"</div>")}',payload)
        check(p.locator('#titleTest').inner_text()==payload and not p.evaluate('!!window.payloadRan'),'report title escaping preserves literal text and blocks event markup')
        p.evaluate("loadBooksFromApi=async()=>[{id:1,title:'Test',status:'Active',inventory:100}];saveCartToStorage([{bookId:1,quantity:1}]);void 0")
        q.evaluate("loadBooksFromApi=async()=>[{id:1,title:'Test',status:'Active',inventory:100}];void 0")
        p.evaluate('incrementCartQuantity(1,1)');q.evaluate("applyAssistantCartActions([{bookId:1,quantity:1}],'cross-tab')")
        check(p.evaluate('loadCartFromStorage()[0].quantity===3'),'manual and assistant writes in separate tabs share cart coordination')
        p.evaluate('removeCartItem(1)');q.evaluate('incrementCartQuantity(1,1)');p.evaluate('reconcileCart([{id:1,title:"Test",status:"Active",inventory:100}])')
        check(p.evaluate('loadCartFromStorage()[0].quantity===1'),'removal and reconciliation retain subsequent additions')
        # Load the actual Favorites script, including its handler and UI feedback.
        p.evaluate("""() => {
            for (const id of ['cartCount','favoritesMessages','favoritesEmptyMessage','favoritesContents','favoritesTableBody']) {
                const element=document.createElement('div'); element.id=id; document.body.appendChild(element);
            }
            window.favoritesReady=Promise.resolve(); window.favoritesLoadError=null;
            window.favoritesAvailable=true; window.reconcileFavorites=()=>[];
            window.updateFavoriteDisplays=()=>{};
        }""")
        p.add_script_tag(path=str(ROOT/'Client/scripts/favorites.js'))
        p.wait_for_function('!favoritesBusy')
        p.evaluate("""() => {
            saveCartToStorage([{bookId:1,quantity:1}]);
            window.favoriteBook={id:1,title:'Test',status:'Active',inventory:100};
            window.favoriteCatalogRequests=[];
            loadBooksFromApi=()=>new Promise(resolve=>favoriteCatalogRequests.push(()=>resolve([favoriteBook])));
            window.favoriteAdd=addFavoriteToCart(favoriteBook);
        }""")
        p.wait_for_function('favoriteCatalogRequests.length===1 && favoritesBusy')
        p.evaluate("window.favoriteAssistant=applyAssistantCartActions([{bookId:1,quantity:1}],'favorites-race');void 0")
        p.wait_for_function('favoriteCatalogRequests.length===2')
        p.evaluate('favoriteCatalogRequests[1]()'); p.evaluate('favoriteAssistant')
        receipt=p.evaluate("readCartEnvelope().assistantReceipts['favorites-race']")
        assert p.evaluate('loadCartFromStorage()[0].quantity===2')
        p.evaluate('favoriteCatalogRequests[0]()'); p.evaluate('favoriteAdd')
        check(p.evaluate('loadCartFromStorage()[0].quantity===3') and
              p.evaluate("readCartEnvelope().assistantReceipts['favorites-race']")==receipt and
              p.evaluate("!favoritesBusy && cartCount.textContent==='3' && favoritesMessages.textContent==='Test added to your cart.'"),
              'actual Favorites handler preserves concurrent assistant addition, receipt, and UI feedback')
        p.evaluate("loadBooksFromApi=async()=>[{id:1,title:'Test',status:'Active',inventory:4}];saveCartToStorage([{bookId:1,quantity:2}]);void 0")
        p.evaluate("applyAssistantCartActions([{bookId:1,quantity:99,quantityMode:'maximum'}],'maximum-stock')")
        p.evaluate("applyAssistantCartActions([{bookId:1,quantity:99,quantityMode:'maximum'}],'maximum-stock')")
        check(p.evaluate("loadCartFromStorage()[0].quantity===4 && readCartEnvelope().assistantReceipts['maximum-stock'][0].includes('Added 2')"),'maximum addition revalidates changed stock and retries without duplicates')
        p.evaluate("loadBooksFromApi=async()=>[{id:1,title:'Available',status:'Active',inventory:4},{id:2,title:'Unavailable',status:'Active',inventory:0}];saveCartToStorage([]);void 0")
        results=p.evaluate("applyAssistantCartActions([{bookId:1,quantity:1},{bookId:2,quantity:1}],'partial-outcome')")
        check('Added 1' in results[0] and 'Could not add' in results[1] and p.evaluate('loadCartFromStorage().length===1'),'partial additions report committed successes and validation failures')
        browser.close()
