"""Opt-in live language acceptance; calls a running local API, never commits cart actions.
Run after configuring your own authorized MIS key:
  python3 tests/live_mis_acceptance.py --allow-live
Review the printed interpretation outcomes; this is not a semantic oracle.
"""
import argparse,json,urllib.request,uuid
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--allow-live',action='store_true',help='Authorize requests through the local API to its configured MIS provider')
parser.add_argument('--base',default='http://localhost:5187')
args=parser.parse_args()
if not args.allow_live: parser.error('--allow-live is required; no provider requests were made')
conversations=[
 ['Hello! I am requesting two copies of The Bible for my cart.','The Holy Bible, King James Version.'],
 ['Find three fantasy books under $15.','Something cheaper.','Same genre, another author.','Add the second one.'],
 ['Show the Hunger Games collection.','Put it in order.','I meant reading order, not buying.','Add the collection.','Only the ones I do not already have.'],
 ['Before we continue, please add Never Let Me Go.','Make it two total.','Add two more.'],
 ['Add two copies of Harry Potter.','Two copies, actually.','Never mind.','The second one.'],
 ['How would I add a book?','Do not add anything.','What if I asked for all available copies?'],
 ['Add as many additional copies of The Hobbit as stock allows.']]
for conversation in conversations:
    history=[];continuation=None
    print('\nNEW CONVERSATION (proposals only; cart is not changed)')
    for text in conversation:
        history.append(dict(role='user',content=text))
        data=dict(requestId=str(uuid.uuid4()),continuation=continuation,cart=[],messages=history)
        request=urllib.request.Request(args.base+'/api/assistant/chat',data=json.dumps(data).encode(),headers={'Content-Type':'application/json'})
        try:
            with urllib.request.urlopen(request,timeout=310) as response: result=json.load(response)
        except Exception as error:
            print('FAILED:',type(error).__name__);break
        print('Customer:',text);print('Assistant:',result['reply'])
        print('Catalog:',[(b['id'],b['title']) for b in result['books']])
        print('Proposed additions:',[(a.get('bookId'),a.get('quantity'),a.get('quantityMode')) for a in result['actions'] if a['type']=='addToCart'])
        continuation=result.get('continuation');history.append(dict(role='assistant',content=result['reply']))
