// Temporary checkout selections and customer input validation.

const CHECKOUT_STORAGE_KEY = 'checkoutState';

// --- Temporary checkout state ---

function saveCheckoutState(mode, items, requestKey = crypto.randomUUID()) {
    const checkoutState = {
        mode: mode,
        requestKey,
        items: items.map(function (item) {
            return {
                bookId: item.bookId,
                quantity: item.quantity,
                price: item.price
            };
        }),
        createdAt: new Date().toISOString()
    };

    sessionStorage.setItem(
        CHECKOUT_STORAGE_KEY,
        JSON.stringify(checkoutState)
    );
}

function readCheckoutStorage(key) {
    try { return sessionStorage.getItem(key); }
    catch (_) { storageFeedback('Browser storage is unavailable. Do not submit another purchase until storage is restored and any pending purchase is checked.'); return key === 'purchaseUncertain' ? 'true' : null; }
}
function readPendingPurchase() {
    const raw = readCheckoutStorage('pendingPurchase');
    if (!raw) return null;
    try {
        const value = JSON.parse(raw);
        if (!value?.request || typeof value.request.requestKey !== 'string' || !/^[0-9a-f-]{36}$/i.test(value.request.requestKey) || !Array.isArray(value.request.items) || !value.request.items.length || !value.request.items.every(i => i && Number.isSafeInteger(i.bookId) && i.bookId > 0 && Number.isSafeInteger(i.quantity) && i.quantity > 0) || !['cart','buyNow'].includes(value.mode)) throw new Error();
        return value;
    } catch (_) {
        storageFeedback('Pending purchase recovery data is unreadable. It has been preserved. Check order history or ask store staff before purchasing again.');
        return null;
    }
}
function loadCheckoutState() {
    try {
        const raw = readCheckoutStorage(CHECKOUT_STORAGE_KEY);
        if (!raw) return null;
        const value = JSON.parse(raw);
        if (!value || !['cart','buyNow'].includes(value.mode) || typeof value.requestKey !== 'string' || !/^[0-9a-f-]{36}$/i.test(value.requestKey) || !Array.isArray(value.items) || !value.items.length ||
            !value.items.every(i => i && Number.isSafeInteger(i.bookId) && i.bookId > 0 && Number.isSafeInteger(i.quantity) && i.quantity > 0 && Number.isFinite(i.price) && i.price >= 0)) throw new Error();
        return value;
    } catch (_) {
        storageFeedback('Saved checkout selection is invalid. Review your cart. Any pending purchase remains preserved for confirmation.');
        return null;
    }
}

function clearCheckoutState() {
    sessionStorage.removeItem(CHECKOUT_STORAGE_KEY);
}

// --- Customer input validation ---

function getCustomerInformationError(customerInfo) {
    if (!customerInfo || typeof customerInfo.name !== 'string') {
        return 'Customer name is required.';
    }

    if (typeof customerInfo.email !== 'string') {
        return 'Customer email is required.';
    }

    const name = customerInfo.name.trim();
    const email = customerInfo.email.trim();

    if (!name) {
        return 'Customer name is required.';
    }

    if (!email) {
        return 'Customer email is required.';
    }

    const basicEmailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

    if (!basicEmailPattern.test(email)) {
        return 'Please enter a valid email address.';
    }

    return '';
}

