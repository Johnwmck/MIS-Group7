"""Opt-in live MIS review. Local simulated cart only; never commits browser writes or purchases."""
import argparse, json, urllib.request, uuid

def messages_for_browser(history):
    messages=[]
    for turn in history:
        content=turn['content']
        if turn['role']=='assistant' and turn.get('books'):
            content+='\n[Books shown: '+ '; '.join('#'+str(b['id'])+' '+b['title']+' by '+b['author']+' $'+str(b['salePrice'] if b.get('salePrice') is not None else b['price']) for b in turn['books'])+']'
        messages.append(dict(role=turn['role'],content=content[:2000]))
    return messages

def build_request(history, cart, continuation):
    return dict(requestId=str(uuid.uuid4()),continuation=continuation,cart=[dict(i) for i in cart],messages=messages_for_browser(history))

def simulate_additions(actions, cart, catalog):
    """Validate against a fresh catalog snapshot; no reservation or real commit is implied."""
    result=[dict(i) for i in cart]; outcomes=[]
    for action in actions:
        if action.get('type')!='addToCart': continue
        book=next((b for b in catalog if b['id']==action.get('bookId')),None)
        item=next((i for i in result if i['bookId']==action.get('bookId')),None)
        old=item['quantity'] if item else 0
        quantity=action.get('quantity')
        if action.get('quantityMode')=='maximum' and book: quantity=max(0,min(1000,book['inventory'])-old)
        if not book or book['status']!='Active' or book.get('manualStockOverride') or type(quantity)!=int or quantity<1 or old+quantity>min(1000,book['inventory']):
            outcomes.append('SIMULATION rejected proposal for book '+str(action.get('bookId')));continue
        if item: item['quantity']+=quantity
        else: result.append(dict(bookId=book['id'],quantity=quantity))
        outcomes.append('SIMULATION accepted '+str(quantity)+' additional copies of '+book['title'])
    return result,outcomes

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--allow-live',action='store_true');parser.add_argument('--base',default='http://localhost:5187')
    args=parser.parse_args()
    if not args.allow_live: parser.error('--allow-live is required; no calls made')
    def call(path,data=None):
        request=urllib.request.Request(args.base+path,data=None if data is None else json.dumps(data).encode(),headers={'Content-Type':'application/json'})
        with urllib.request.urlopen(request,timeout=310) as response:return json.load(response)
    failures=0;violations=[];requests=0;rejected=0
    try: catalog=call('/api/books')
    except Exception as error: print('Catalog unavailable:',type(error).__name__);return 1
    series=next((b for b in catalog if 'Hunger Games' in (b.get('seriesName') or '') and b['inventory']>0),None)
    maximum=next((b for b in catalog if b['inventory']>1 and b['status']=='Active' and not b.get('manualStockOverride')),None)
    scenarios=[('edition',[],['Add two copies of The Bible to my cart.','The Holy Bible, King James Version.']),
      ('recommendation',[],['Recommend fantasy under $15.','Something cheaper.','Another author.','Add the second one.']),
      ('reading',[],['Show the Hunger Games collection.','Can you put it in order?']),
      ('cancellation',[],['Add two copies of Harry Potter.','Never mind.','The second one.'])]
    if series:
        for choice in ['Only missing books.','Include duplicates; another copy of each.']:
            scenarios.append((choice,[dict(bookId=series['id'],quantity=1)],['Add the Hunger Games collection.',choice]))
    if maximum: scenarios.append(('maximum',[dict(bookId=maximum['id'],quantity=maximum['inventory']-1)],['Add the maximum additional copies of '+maximum['title']+'.']))
    for name,cart,texts in scenarios:
        history=[];continuation=None
        print('\nSCENARIO',name,'SIMULATED starting cart:',cart)
        for text in texts:
            history.append(dict(role='user',content=text)); requests+=1
            try: result=call('/api/assistant/chat',build_request(history,cart,continuation))
            except Exception as error: failures+=1;print('REQUEST FAILED:',type(error).__name__);break
            print('CUSTOMER:',text,'\nREPLY:',result['reply'])
            print('DISPLAYED:',[(b['id'],b['title'],b.get('salePrice') if b.get('salePrice') is not None else b['price'],b['availability']) for b in result['books']])
            print('PROPOSED ONLY:',result['actions'])
            ids=[a.get('bookId') for a in result['actions'] if a.get('type')=='addToCart']
            if len(ids)!=len(set(ids)):violations.append(name+': duplicate action IDs')
            if any(type(a.get('quantity'))!=int or a['quantity']<1 for a in result['actions'] if a.get('type')=='addToCart'):violations.append(name+': invalid proposed quantity')
            if name=='reading' and ids:violations.append(name+': cart proposal during read-only scenario')
            if any(a.get('type') not in ['addToCart','navigate'] for a in result['actions']):violations.append(name+': unsupported action')
            try: cart,outcomes=simulate_additions(result['actions'],cart,call('/api/books'))
            except Exception as error: failures+=1;print('SIMULATION FAILED:',type(error).__name__);break
            rejected+=sum('rejected' in outcome for outcome in outcomes)
            for outcome in outcomes:print(outcome)
            if any('rejected' in o for o in outcomes):print('REVIEW: rejected proposals may reflect changed inventory; inspect above.')
            print('SIMULATED resulting cart:',cart,'(not a browser commit; stock is not reserved)')
            continuation=result.get('continuation')
            history.append(dict(role='assistant',content=' '.join(outcomes) if outcomes else result['reply'],books=result['books']))
    print('\nSUMMARY:',requests,'requests;',failures,'failures;',len(violations),'observed invariant violations;',rejected,'simulation rejections')
    for violation in violations:print(violation)
    print('HUMAN REVIEW REQUIRED: semantic intent, references, duplicate choices, reading order and explanations. No real cart writes or purchases occurred.')
    return 1 if failures or violations else 0
if __name__=='__main__':raise SystemExit(main())
