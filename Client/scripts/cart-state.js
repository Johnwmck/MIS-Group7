// Saved cart selections and validation against current API books.
// Depends on api.js and book-utils.js.

const CART_STORAGE_KEY = 'savedCart';

// --- Saved selections ---

// Cart entries store book IDs and quantities, then resolve current book data
// from the catalog whenever the cart is displayed or purchased.
function storageFeedback(message) {
    let notice = document.getElementById('storageRecoveryNotice');
    if (!notice && document.body) {
        notice = document.createElement('p'); notice.id = 'storageRecoveryNotice';
        notice.className = 'alert alert-warning'; notice.setAttribute('role', 'alert');
        document.body.prepend(notice);
    }
    if (notice) notice.textContent = message;
}
function readCartEnvelope() {
    let raw;
    try { raw = localStorage.getItem(CART_STORAGE_KEY); }
    catch (_) { storageFeedback('Browser storage is unavailable. Cart changes cannot be saved.'); throw new Error('Browser storage is unavailable.'); }
    let saved;
    try { saved = JSON.parse(raw || '[]'); } catch (_) { saved = null; }
    const source = Array.isArray(saved) ? saved : saved?.items;
    const items = [], seen = new Set();
    for (const item of Array.isArray(source) ? source : []) {
        if (item && Number.isSafeInteger(item.bookId) && item.bookId > 0 && Number.isSafeInteger(item.quantity) && item.quantity > 0 && !seen.has(item.bookId)) {
            items.push({bookId:item.bookId, quantity:item.quantity}); seen.add(item.bookId);
        }
    }
    const receipts = Object.fromEntries(Object.entries(saved?.assistantReceipts || {}).filter(([key,value]) => key && Array.isArray(value) && value.every(v => typeof v === 'string')));
    if (!Array.isArray(source) || items.length !== source.length) storageFeedback('Invalid saved cart entries were ignored. Review your cart. Pending purchases are preserved.');
    return { items, assistantReceipts: receipts };
}
function loadCartFromStorage() { try { return readCartEnvelope().items; } catch (_) { return []; } }
function writeCartEnvelope(saved) {
    try { localStorage.setItem(CART_STORAGE_KEY, JSON.stringify(saved)); }
    catch (_) { storageFeedback('Cart could not be saved. Enable browser storage and retry.'); throw new Error('Cart could not be saved.'); }
}
function saveCartToStorage(items) { writeCartEnvelope({ ...readCartEnvelope(), items }); }
function withCartLock(work) {
    if (!navigator.locks) {
        storageFeedback('Cart editing requires a browser with Web Locks support. Use a current browser over localhost or HTTPS.');
        return Promise.reject(new Error('Safe cart editing is unavailable in this browser.'));
    }
    return navigator.locks.request('team7-cart', work);
}

// --- Post-purchase cleanup of the current shared cart ---

function subtractPurchasedCartItems(purchasedItems) {
    return withCartLock(() => {
    const purchasedQuantities = new Map();
    purchasedItems.forEach(function (item) {
        purchasedQuantities.set(item.bookId,
            (purchasedQuantities.get(item.bookId) || 0) + item.quantity);
    });
    // Read shared storage after purchase confirmation. Preserve additions from
    // other tabs while the request was in flight, including extra copies.
    const remaining = loadCartFromStorage().map(function (item) {
        return { bookId: item.bookId,
            quantity: Math.max(0, item.quantity - (purchasedQuantities.get(item.bookId) || 0)) };
    }).filter(function (item) { return item.quantity > 0; });
    saveCartToStorage(remaining);
    });
}

function getCartItemCount(cartItems) {
    let count = 0;

    cartItems.forEach(function (item) {
        count += item.quantity;
    });

    return count;
}

// --- Selection validation against current API inventory ---

function getCartQuantityError(book, quantity) {
    if (!book) {
        return 'This book is no longer in the catalog.';
    }

    if (book.status !== 'Active' || isBookOutOfStock(book)) {
        return 'This book is currently unavailable.';
    }

    if (!Number.isInteger(quantity) || quantity < 1) {
        return 'Please choose a whole-number quantity of at least 1.';
    }

    if (quantity > book.inventory) {
        return 'The requested quantity exceeds the available stock.';
    }

    return '';

}

async function setCartQuantity(bookId, quantity, increment = false) {
    const books = await loadBooksFromApi();
    return withCartLock(() => {
    if (increment) quantity += loadCartFromStorage().find(i => i.bookId === bookId)?.quantity || 0;
    const book = books.find(function (book) {
        return book.id === bookId;
    });

    const error = getCartQuantityError(book, quantity);
    if (error) {
        return error;
    }

    const cartItems = loadCartFromStorage();
    const existingItem = cartItems.find(function (item) {
        return item.bookId === bookId;
    });

    if (existingItem) {
        existingItem.quantity = quantity;
    } else {
        cartItems.push({ bookId: bookId, quantity: quantity });
    }

    saveCartToStorage(cartItems);
    return '';
    });
}
function incrementCartQuantity(bookId, quantity = 1) { return setCartQuantity(bookId, quantity, true); }

// --- Reconciliation after catalog/inventory changes ---
// Optional preloaded books avoid another request when the page already has
// current API data. No browser catalog is used as a fallback.
async function reconcileCart(books = null) {
    // Fetch before reading or changing cart state. A failed request preserves it.
    books = books || await loadBooksFromApi();
    return withCartLock(() => {
    const cartItems = loadCartFromStorage();
    const updatedItems = [];
    const messages = [];

    cartItems.forEach(function (item) {
        if (!item || !Number.isInteger(item.bookId) ||
            !Number.isInteger(item.quantity) || item.quantity < 1) {
            messages.push('An invalid cart entry was removed.');
            return;
        }
        const book = books.find(function (book) {
            return book.id === item.bookId;
        });

        if (!book) {
            messages.push('A book was removed from your cart because it is no longer in the catalog.');
            return;
        }

        if (book.status !== 'Active' || isBookOutOfStock(book)) {
            messages.push(book.title + ' was removed because it is unavailable.');
            return;
        }

        const quantity = Math.min(item.quantity, book.inventory);

        if (quantity < item.quantity) {
            messages.push(book.title + ': quantity reduced to ' + quantity + ' because stock changed.');
        }

        updatedItems.push({ bookId: item.bookId, quantity: quantity });
    });

    if (messages.length > 0) {
        saveCartToStorage(updatedItems);
    }

    return { cartItems: updatedItems, messages: messages };
    });
}

function removeCartItem(bookId) {
    return withCartLock(() => {
    const cartItems = loadCartFromStorage();

    const remainingItems = cartItems.filter(function (item) {
        return item.bookId !== bookId;
    });

    saveCartToStorage(remainingItems);
    });
}


// Cart changes and action receipts share one localStorage write. A restored or retried
// chat turn cannot add twice, even if navigation happens immediately after the write.
async function applyAssistantCartActions(actions, requestId, operation = {}) {
    const check = () => {
        if (operation.signal?.aborted || (operation.valid && !operation.valid())) throw new DOMException('Cancelled', 'AbortError');
    };
    const run = async () => {
        check();
        const saved = readCartEnvelope();
        const receipts = saved.assistantReceipts || {};
        if (receipts[requestId]) return receipts[requestId];
        const books = await loadBooksFromApi(operation.signal);
        check();
        if (operation.validate) await operation.validate();
        check();
        // Re-read after the API call to preserve intervening manual additions.
        const latest = readCartEnvelope();
        if (latest.assistantReceipts?.[requestId]) return latest.assistantReceipts[requestId];
        const cart = loadCartFromStorage();
        const results = [], seen = new Set();
        for (const action of actions) {
            if (seen.has(action.bookId)) continue; seen.add(action.bookId);
            const book = books.find(b => b.id === action.bookId);
            const item = cart.find(i => i.bookId === action.bookId);
            const additional = action.quantityMode === 'maximum' ? Math.max(0, Math.min(1000, book?.inventory || 0) - (item?.quantity || 0)) : action.quantity;
            const quantity = (item?.quantity || 0) + additional;
            const error = additional < 1 ? 'No additional copies are available.' : quantity > 1000 ? 'The cart limit is 1000 copies.' : getCartQuantityError(book, quantity);
            if (error) { results.push('Could not add ' + (book?.title || 'this book') + ': ' + error); continue; }
            if (item) item.quantity = quantity; else cart.push({ bookId: book.id, quantity });
            results.push('Added ' + additional + ' × ' + book.title + ' to your cart.');
        }
        const updated = { ...(latest.assistantReceipts || {}), [requestId]: results };
        check();
        writeCartEnvelope({ items: cart, assistantReceipts: updated });
        window.dispatchEvent(new Event('cartchanged'));
        const count = document.getElementById('cartCount'); if (count) count.textContent = getCartItemCount(cart);
        return results;
    };
    return withCartLock(run);
}
