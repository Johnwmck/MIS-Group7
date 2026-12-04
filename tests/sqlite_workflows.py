"""Additional database-backed HTTP workflows, using the integration test's isolated store."""
import concurrent.futures, contextlib, copy, json, sqlite3, urllib.error, urllib.request

def run(base, Api, admin, check, database_path):
    member=Api(base); member.register('sqlite-member@example.com')
    other=Api(base); other.register('sqlite-other@example.com')
    template=admin.call('GET','/api/books/3')
    too_large=admin.call('POST','/api/books',{**template,'price':100000000000000000},400)
    check('$1,000,000' in too_large['error'],'catalog rejects unrepresentable prices with an explicit input limit')
    admin.call('POST','/api/books',{**template,'price':1.001},400)
    admin.call('PUT','/api/books/3',{**template,'price':1000000.01},400)
    check(admin.call('GET','/api/books/3')['revision']==template['revision'],'invalid monetary input leaves the original record untouched')
    boundary=admin.call('POST','/api/books',{**template,'title':'Boundary price fixture','price':1000000},201)
    check(boundary['price']==1000000,'maximum supported catalog price persists exactly')
    admin.call('DELETE',f"/api/books/{boundary['id']}",status=204)
    book=admin.call('POST','/api/books',{**template,'title':'SQLite historical test book','price':10.05,'inventory':1,'manualStockOverride':False,'status':'Active'},201)
    book_id=book['id']
    stale=copy.deepcopy(book)
    edited=admin.call('PUT',f'/api/books/{book_id}',{**book,'description':'SQLite catalog edit'})
    admin.call('PUT',f'/api/books/{book_id}',stale,409)
    check(edited['revision']!=stale['revision'],'SQLite catalog CRUD preserves revision conflicts')
    member.call('PUT',f'/api/customers/me/favorites/{book_id}',{})
    offer=admin.call('POST','/api/promotions',dict(name='SQLite historical offer',bookIds=[book_id],percentOff=10,
        startsAt='2020-01-01T00:00:00Z',endsAt='2090-01-01T00:00:00Z',membersOnly=False,active=True))
    requests=[member.purchase([(book_id,1)]),other.purchase([(book_id,1)])]
    def submit(pair):
        client, request=pair
        req=urllib.request.Request(base+'/api/orders',data=json.dumps(request).encode(),headers={'Content-Type':'application/json'},method='POST')
        try: response=client.opener.open(req,timeout=30)
        except urllib.error.HTTPError as e: response=e
        return response.status,json.loads(response.read())
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        results=list(pool.map(submit,zip([member,other],requests)))
    check(sorted(r[0] for r in results)==[201,409] and admin.call('GET',f'/api/books/{book_id}')['inventory']==0,
        'concurrent last-copy checkouts produce one sale and one stock conflict')
    winner=0 if results[0][0]==201 else 1; owner=[member,other][winner]; receipt=results[winner][1]
    check(receipt['items'][0]['price']==9.05 and receipt['tax']==.91 and receipt['total']==9.96,
        'SQLite checkout preserves per-unit discount rounding and 10 percent tax')
    paid=copy.deepcopy(receipt)
    current=admin.call('GET',f'/api/books/{book_id}')
    admin.call('PUT',f'/api/books/{book_id}',{**current,'title':'Changed title','price':99.99})
    check(owner.call('GET',f"/api/orders/{receipt['id']}")['items']==paid['items'],'catalog edits preserve historical title, price and promotion snapshots')
    admin.call('DELETE',f'/api/books/{book_id}',status=204)
    check(owner.call('GET',f"/api/orders/{receipt['id']}")['items']==paid['items'] and book_id not in member.call('GET','/api/customers/me/favorites'),
        'deleting a book preserves receipts and hides dangling favorites')
    updated=next(p for p in admin.call('GET','/api/promotions/manage') if p['id']==offer['id'])
    check(updated['bookIds']==[] and not updated['active'],'catalog deletion removes promotion links and deactivates empty offer')
    owner.call('POST',f"/api/customers/me/orders/{receipt['id']}/cancel",dict(reason='No longer needed'))
    approved=admin.call('POST',f"/api/orders/{receipt['id']}/cancellation/approve",{})
    check(approved['cancellation']['status']=='Approved' and approved['total']==paid['total'] and
        owner.call('GET','/api/customers/me/rewards')['balance']==0,
        'accepted cancellation of deleted book reverses rewards without recreating catalog row')
    owner.call('POST',f"/api/customers/me/orders/{receipt['id']}/cancel",dict(reason='No longer needed'),409)
    with contextlib.closing(sqlite3.connect(database_path)) as database:
        check(database.execute('SELECT count(*) FROM OrderItems WHERE OrderId=?',(receipt['id'],)).fetchone()[0]==1 and
            database.execute("SELECT count(*) FROM Cancellations WHERE OrderId=? AND Status='Approved' AND DecidedBy IS NOT NULL",(receipt['id'],)).fetchone()[0]==1 and
            database.execute('SELECT count(*) FROM RewardEntries WHERE OrderId=?',(receipt['id'],)).fetchone()[0]==4,
            'SQL inspection confirms retained item, one approved cancellation and unique reversal entries')

    profile=Api(base); profile.register('closeout-profile@example.com')
    old_session=Api(base)
    old_session.call('POST','/api/customers/login',dict(email='closeout-profile@example.com',password='test-password-123'))
    updated=profile.call('PUT','/api/customers/me',dict(firstName='Updated',lastName='Reader',email='updated-profile@example.com',phone=None))
    check(updated['firstName']=='Updated' and profile.call('GET','/api/customers/me')['email']=='updated-profile@example.com',
          'profile update persists and renews the signed-in session')
    profile.call('POST','/api/customers/me/password',dict(currentPassword='test-password-123',newPassword='different-test-password-123'),204)
    old_session.call('GET','/api/customers/me/orders',status=401)
    profile.call('POST','/api/customers/logout',{},204)
    profile.call('POST','/api/customers/login',dict(email='updated-profile@example.com',password='test-password-123'),401)
    profile.call('POST','/api/customers/login',dict(email='updated-profile@example.com',password='different-test-password-123'))
    check(True,'password change invalidates old cookies and old password')
    card=dict(brand='Demo card',last4='3456',expMonth=12,expYear=2090,nameOnCard='Demo Reader')
    from datetime import datetime, timezone
    card['expYear']=datetime.now(timezone.utc).year+1
    cards=profile.call('POST','/api/customers/me/payment-methods',card)
    profile.call('POST','/api/customers/me/payment-methods',card,409)
    check(len(cards)==1 and cards[0]['last4']=='3456' and cards[0]['isDefault'] and
          profile.call('GET','/api/customers/me/payment-methods')==cards,'saved demo payment summaries persist with a default and duplicate protection')
    check(profile.call('DELETE',f"/api/customers/me/payment-methods/{cards[0]['id']}")==[],
          'saved demo payment summary can be removed')
