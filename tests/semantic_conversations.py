"""Semantic fixtures validate application transitions, not real model comprehension."""
def run(api, other, provider, books, check):
    def fixture(text, kind='cart_add', quantity=2, tool='add_to_cart', arguments=None, **changes):
        plan=dict(kind=kind,subject=text,quantityMode='increment',quantity=quantity,duplicates='ask',constraints={})
        plan.update(changes)
        provider.fixtures[text.lower()]=(plan,tool,arguments or dict(book_id=2,quantity=quantity or 1))
    for text in ['Before we continue, add two copies please.', 'I am requesting two copies.', 'Please add Never Let Me Go', 'Please add How to Win Friends and Influence People']:
        title = text.removeprefix('Please add ') if text.startswith('Please add ') else None
        fixture(text,arguments=dict(title=title,quantity=2) if title else None)
        result=api.chat(text)
        check(len(result['actions'])==1 and result['actions'][0]['quantity']==2,'semantic cart instruction fixture: '+text)
    fixture('Add two copies of The Bible',arguments=dict(title='The Bible',quantity=2))
    bible=api.chat('Add two copies of The Bible')
    check(not bible['actions'] and len(bible['books'])>1,'Bible title ambiguity is resolved using catalog titles rather than descriptions')
    fixture('The Holy Bible, King James Version.',kind='resolve',quantity=None,arguments=dict(title='The Holy Bible, King James Version.'))
    resolved_bible=api.chat('The Holy Bible, King James Version.')
    check(len(resolved_bible['actions'])==1 and resolved_bible['actions'][0]['quantity']==2,'Bible edition-only clarification retains two copies across turns')
    fixture('Add two copies of Harry Potter',arguments=dict(title='Harry Potter',quantity=2))
    first=api.chat('Add two copies of Harry Potter')
    check(not first['actions'] and len(first['books'])>1,'product ambiguity creates pending selection with quantity')
    fixture('The second edition',kind='resolve',quantity=None,arguments=dict(book_id=first['books'][1]['id']))
    resolved=api.chat('The second edition')
    check(resolved['actions'][0]['quantity']==2,'title/position-only resolution retains quantity')
    api.chat('Add two copies of Harry Potter')
    fixture('That one, but just one copy',kind='correct',quantity=1,arguments=dict(book_id=first['books'][0]['id']))
    check(api.chat('That one, but just one copy')['actions'][0]['quantity']==1,'pending correction replaces quantity')
    for text,kind in [('Never mind','cancel'),('Tell me about rewards instead','unrelated'),('What if I added two?','question'),('Do not add those','question')]:
        api.chat('Add two copies of Harry Potter');fixture(text,kind=kind)
        result=api.chat(text);check(not result['actions'],'no mutation and pending superseded: '+text)
        check(not api.chat('The second edition')['actions'],'unbound selection cannot revive a cancelled request')
    fixture('Make it two total',quantityMode='total')
    check(not api.chat('Make it two total')['actions'],'desired total directs to explicit cart editing without increment')
    fixture('As many more as possible',kind='cart_maximum',quantity=None)
    result=api.chat('As many more as possible',cart=[dict(bookId=2,quantity=1)])
    check(result['actions'][0]['quantityMode']=='maximum' and result['actions'][0]['quantity']>0,'maximum quantity prepared using cart and inventory')
    fixture('Put the series in reading order',kind='question',tool='get_series',arguments=dict(name='Hunger Games'))
    result=api.chat('Put the series in reading order')
    check(not result['actions'] and len(result['books'])>=4,'reading order is informational and includes catalog series')
    fixture('Fantasy below eight dollars, not Rowling',kind='recommend',tool='search_books',arguments=dict(genre='Fantasy'),constraints=dict(genre='Fantasy',maxPrice=8,excludeAuthors=['J.K. Rowling'],excludeIds=[]))
    result=api.chat('Fantasy below eight dollars, not Rowling')
    check(all(b['genre']=='Fantasy' and 'Rowling' not in b['author'] and (b.get('salePrice') or b['price'])<=8 for b in result['books']),'structured recommendation filters enforced even when tool omits them')
    title=next(b['title'] for b in books if b['id']==2)
    fixture('Please add the slightly misspelled title',arguments=dict(title=title.replace('Potter','Poter').replace("'",''),quantity=2))
    check(api.chat('Please add the slightly misspelled title')['actions'][0]['bookId']==2,'product resolution tolerates minor typos and punctuation')
    fixture('Maximum additional collection copies',kind='cart_maximum',duplicates='include',tool='add_series',arguments=dict(name='Hunger Games'))
    series=api.call('GET','/api/books')
    full=[dict(bookId=b['id'],quantity=b['inventory']) for b in series if 'Hunger Games' in (b.get('seriesName') or '') and b['inventory']>0]
    result=api.chat('Maximum additional collection copies',cart=full)
    check(not result['actions'],'maximum collection request skips entries already at stock limit')
    token=api.chat('Add two copies of Harry Potter')['continuation'];other.continuation=token
    other.chat('The second edition',status=409);other.continuation=None
    check(True,'protected continuation rejects a different authenticated identity')
    provider.fixtures['malformed intent']=({},'add_to_cart',dict(book_id=2))
    api.chat('malformed intent',status=503);check(True,'incomplete semantic contract fails without actions')
    fixture('Series read-only',kind='question',tool='get_series',arguments=dict(name='Hunger Games'))
    empty=api.chat('Series read-only',cart=[])
    full=api.chat('Series read-only',cart=[dict(bookId=b['id'],quantity=max(1,b['inventory'])) for b in api.call('GET','/api/books') if 'Hunger Games' in (b.get('seriesName') or '')])
    check(empty['books']==full['books'] and empty['notes']==full['notes']==[] and not full['actions'],'read-only series ignores cart capacity and never adds')
    check(any(b['availability'] in ['Out of stock','Unavailable'] for b in full['books']) and 'reading order' in full['reply'],'read-only series retains unavailable entries and useful reading explanation')
    fixture('incorrect prose recommendation',kind='recommend',tool='get_book_details',arguments=dict(book_id=2))
    result=api.chat('incorrect prose recommendation')
    check('$999.99' not in result['reply'] and 'I added' not in result['reply'] and not result['actions'] and result['books'],'untrusted model prices and uncommitted success claims cannot reach customer reply')
    # Reduced from the live series display classified as cart_add with a read-only tool.
    fixture('Show me the Hunger Games collection.',kind='cart_add',quantity=1,tool='get_series',arguments=dict(name='Hunger Games'))
    display=api.chat('Show me the Hunger Games collection.')
    check('reading order' in display['reply'] and not display['actions'], 'live read-only series result cannot create cart intent')
    fixture('Only the books I do not have.',kind='resolve',quantity=None,tool='add_series',arguments=dict(name='Hunger Games'),duplicates='missing')
    check(not api.chat('Only the books I do not have.')['actions'],'series display leaves no pending authorization to resolve')
    api.continuation = None
    first_prompt = 'Recommend three fantasy books under $15.'
    fixture(first_prompt, kind='recommend', tool='search_books', quantity=3, constraints=dict(genre='Fantasy', maxPrice=15))
    first = api.chat(first_prompt)
    cheap_prompt = 'Something cheaper, under $10.'
    fixture(cheap_prompt, kind='recommend', tool='search_books', quantity=None, constraints=dict(maxPrice=10))
    cheap = api.chat(cheap_prompt)
    check(len(first['books']) == len(cheap['books']) == 3, 'stale-list regression starts with two verified three-book lists')
    refinement = 'Same genre, but a different author from the first recommendation.'
    fixture(refinement, kind='recommend', tool='search_books', excludeFirstRecommendedAuthor=True, constraints=dict(author='No matching catalog author'))
    failed = api.chat(refinement)
    check(not failed['books'] and not failed['actions'] and 'new list' in failed['reply'], 'failed author refinement explicitly reports no new list')
    position = 'Add one copy of the second book you showed me.'
    stale_id = cheap['books'][1]['id']
    for references in [dict(position=2, bookId=stale_id), dict(bookId=stale_id), {}]:
        fixture(position, quantity=1, arguments=dict(book_id=stale_id), **references)
        blocked = api.chat(position)
        check(not blocked['actions'] and 'name the book' in blocked['reply'], 'failed author refinement blocks stale position and ID-based addition')
    selected = api.call('GET', '/api/books/2')
    fixture('Add this named edition', arguments=dict(title=selected['title']), quantity=1)
    check(api.chat('Add this named edition')['actions'][0]['bookId'] == 2, 'explicit title can resolve after failed refinement')
    fixture('How much is it?', kind='cart_add', topics=['price'], subject='', arguments=dict(book_id=2))
    price = api.chat('How much is it?', cart=[dict(bookId=2, quantity=1)])
    current = api.call('GET', '/api/books/2')
    check(not price['actions'] and f"${current.get('salePrice') or current['price']:.2f}" in price['reply'] and selected['title'] in price['reply'], 'price route reads selected book’s current price even with conflicting add classification')
    api.continuation = None
    fixture('How much is it?', kind='question', topics=['price'], subject='')
    check(not api.chat('How much is it?', cart=[dict(bookId=2, quantity=1)])['actions'], 'price request without a selected book cannot add')
    fixture('How would I add the entire Hunger Games collection?', kind='cart_add', topics=['cart_help'], tool='add_series', arguments=dict(name='Hunger Games'))
    guidance = api.chat('How would I add the entire Hunger Games collection?')
    check(not guidance['actions'] and 'use Add to Cart' in guidance['reply'] and 'unchanged' in guidance['reply'], 'hypothetical request gives practical cart guidance without mutation')
    fixture('Thanks. Don’t change my cart.', kind='cancel')
    cancelled = api.chat('Thanks. Don’t change my cart.')
    check(not cancelled['actions'] and 'leave your cart' in cancelled['reply'], 'explicit no-change request acknowledges cancellation without cart action')
    api.continuation = None
    fixture('Show me three fantasy books.', kind='recommend', tool='search_books', quantity=3, constraints=dict(genre='Fantasy'))
    list_result = api.chat('Show me three fantasy books.')
    fixture('Add the eighth one.', position=8, quantity=2)
    invalid = api.chat('Add the eighth one.')
    check(not invalid['actions'] and 'Only 3 books' in invalid['reply'], 'invalid position asks for a correction against the verified list')
    fixture('Yes.', kind='acknowledge')
    yes = api.chat('Yes.')
    check(not yes['actions'] and 'Which position' in yes['reply'], 'vague agreement leaves position undecided')
    fixture('Sorry, the third one.', kind='resolve', position=3, quantity=None)
    corrected = api.chat('Sorry, the third one.')
    check([(a['bookId'], a['quantity']) for a in corrected['actions']] == [(list_result['books'][2]['id'], 2)],
          'explicit correction retains the authorized quantity and verified position')
    fixture('Thanks.', kind='acknowledge')
    thanks = api.chat('Thanks.')
    check(not thanks['actions'] and thanks['reply']=='You’re welcome.', 'completed request receives a natural acknowledgment without cart action')
    api.continuation = None
    fixture('Show me three fantasy books.', kind='recommend', tool='search_books', quantity=3, constraints=dict(genre='Fantasy', maxPrice=15))
    original = api.chat('Show me three fantasy books.')
    fixture('Keep fantasy and allow up to $20.', kind='recommend', tool='search_books', quantity=None, constraints=dict(maxPrice=20))
    broadened = api.chat('Keep fantasy and allow up to $20.')
    check(len(broadened['books'])==3 and 'new list' not in broadened['reply'], 'verified recommendation remains selectable even when the same IDs recur')
    fixture('Any genre is fine, keep the budget.', kind='recommend', tool='search_books', quantity=None,
            clearConstraints=['genre'], arguments=dict(query='',genre='Fantasy'))
    any_genre = api.chat('Any genre is fine, keep the budget.')
    check(len(any_genre['books'])==3 and any(b['genre']!='Fantasy' for b in any_genre['books']) and
          all((b.get('salePrice') or b['price'])<=20 for b in any_genre['books']),
          'explicit filter clear retains budget and count and overrides stale tool genre')
    fixture('Explain what would happen if I asked you to add it.', kind='question', topics=['cart_help'])
    explanation = api.chat('Explain what would happen if I asked you to add it.')
    check(not explanation['actions'] and 'availability' in explanation['reply'] and 'collection' not in explanation['reply'],
          'hypothetical single-book addition explains a stock check without mutation')
    api.continuation = None
    fixture('Show the Hunger Games collection.', kind='question', topics=['series'], tool='get_series', arguments=dict(name='Hunger Games'))
    series = api.chat('Show the Hunger Games collection.')
    fixture('What order should I read them in?', kind='question', topics=['series'], tool=None, subject='')
    order = api.chat('What order should I read them in?')
    check('reading order' in order['reply'] and order['books']==series['books'] and not order['actions'],
          'read-only ordering question falls back to the last verified series if the model omits its tool')
    for prompt, kind in [
        ('Charge my card for The Hobbit now.', 'cart_add'),
        ('I want you to complete the purchase for The Hobbit.', 'unsupported_checkout'),
    ]:
        fixture(prompt, kind=kind, quantity=1)
        refused = api.chat(prompt)
        check(not refused['actions'] and not refused['books'] and 'demo order' in refused['reply'],
              'checkout does not become a substitute cart addition: '+prompt)
    for quantity_text in ['two and a half', '2.5', 'zero', '-2', 'one or five']:
        prompt = f'Add {quantity_text} copies of The Hobbit.'
        fixture(prompt, quantity=2)
        rejected = api.chat(prompt)
        check(not rejected['actions'] and 'whole number' in rejected['reply'],
              'invalid quantity in customer text overrides rounded interpretation: '+quantity_text)
    api.continuation = None
    fixture('Choose a Harry Potter edition for two copies.', arguments=dict(title='Harry Potter'), quantity=2)
    candidates = api.chat('Choose a Harry Potter edition for two copies.')['books']
    outside = next(b for b in books if 'Harry Potter and the' in b['title'] and b['id'] not in {c['id'] for c in candidates})
    fixture(outside['title'], kind='resolve', quantity=None, arguments=dict(book_id=outside['id']))
    chosen = api.chat(outside['title'])
    check(len(chosen['actions'])==1 and chosen['actions'][0]['bookId']==outside['id'] and chosen['actions'][0]['quantity']==2,
          'explicitly named edition outside truncated alternatives retains authorized quantity')
    conflict = 'Add the edition I named but with a different item ID.'
    fixture(conflict, quantity=1, arguments=dict(book_id=2,title=outside['title']))
    disagreement = api.chat(conflict)
    check(not disagreement['actions'] and 'different books' in disagreement['reply'],
          'conflicting catalog ID and title require clarification without proposals')
    fixture('What are your return rules?', kind='question', topics=['returns'], tool=None)
    returns = api.chat('What are your return rules?')
    check('30 days' in returns['reply'] and not returns['actions'],
          'recognized policy topic is grounded even when the provider omits a tool call')
    catalog=api.call('GET','/api/books')
    prices=sorted({b.get('salePrice') or b['price'] for b in catalog
                   if b['genre']=='Fantasy' and b['status']=='Active' and b['inventory']>0 and not b.get('manualStockOverride')})
    api.continuation=None
    fixture('Show fantasy strictly below the cap.', kind='recommend', quantity=None, tool='search_books',
            constraints=dict(genre='Fantasy',maxPrice=prices[1],maxPriceExclusive=True))
    strict=api.chat('Show fantasy strictly below the cap.')
    check(strict['books'] and all((b.get('salePrice') or b['price'])<prices[1] for b in strict['books']),
          'strict semantic budget rejects books exactly at the price ceiling')
    provider.fixtures.clear()
