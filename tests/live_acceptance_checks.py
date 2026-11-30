"""Offline checks: importing the live runner makes no requests."""
from live_mis_acceptance import build_request, simulate_additions
book=dict(id=7,title='A & B',author='Writer',price=12.99,salePrice=11.99,status='Active',inventory=3)
history=[dict(role='assistant',content='Consider this.',books=[book]),dict(role='user',content='Add the first one.')]
request=build_request(history,[dict(bookId=7,quantity=1)],'protected')
assert request['messages'][0]['content']=='Consider this.\n[Books shown: #7 A & B by Writer $11.99]'
assert request['continuation']=='protected' and request['cart']==[dict(bookId=7,quantity=1)]
cart,outcomes=simulate_additions([dict(type='addToCart',bookId=7,quantity=99,quantityMode='maximum')],request['cart'],[book])
assert cart==[dict(bookId=7,quantity=3)] and request['cart'][0]['quantity']==1
cart,outcomes=simulate_additions([dict(type='addToCart',bookId=7,quantity=1)],cart,[book])
assert 'rejected' in outcomes[0] and cart[0]['quantity']==3
print('4 live acceptance context/simulation checks passed (offline).')
