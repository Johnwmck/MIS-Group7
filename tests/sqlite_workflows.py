"""Additional database-backed HTTP workflows, using the integration test's isolated store."""
import concurrent.futures, contextlib, copy, json, sqlite3, urllib.error, urllib.request

def run(base, Api, admin, check, database_path):
    member=Api(base); member.register('sqlite-member@example.com')
    other=Api(base); other.register('sqlite-other@example.com')
    template=admin.call('GET','/api/books/3')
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
    refunded=owner.call('POST',f"/api/customers/me/orders/{receipt['id']}/refund",dict(type='Cancellation',reason='No longer needed'))
    check(refunded['refund']['total']==paid['total'] and owner.call('GET','/api/customers/me/rewards')['balance']==0,
        'cancellation of deleted book refunds original total and reverses rewards without recreating catalog row')
    owner.call('POST',f"/api/customers/me/orders/{receipt['id']}/refund",dict(type='Cancellation',reason='No longer needed'),409)
    with contextlib.closing(sqlite3.connect(database_path)) as database:
        check(database.execute('SELECT count(*) FROM OrderItems WHERE OrderId=?',(receipt['id'],)).fetchone()[0]==1 and
            database.execute('SELECT count(*) FROM Refunds WHERE OrderId=?',(receipt['id'],)).fetchone()[0]==1 and
            database.execute('SELECT count(*) FROM RewardEntries WHERE OrderId=?',(receipt['id'],)).fetchone()[0]==4,
            'SQL inspection confirms retained item, one refund and unique reversal entries')
