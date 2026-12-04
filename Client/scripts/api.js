// Same-origin API access. No browser catalog or order fallback.

// --- Explicit demo reset ---

async function resetDemoInApi() {
    const response = await fetch('/api/demo/reset', { method: 'POST' });
    if (!response.ok) {
        const result = await response.json();
        throw new Error(result.error || result.title || 'Unable to reset demo data.');
    }
}

// --- Catalog collection loading ---

async function loadBooksFromApi(signal) {
    const response = await fetch('/api/books', { signal });

    if (!response.ok) {
        throw new Error('Failed to load books: HTTP ' + response.status);
    }

    const books = await response.json();

    if (!Array.isArray(books)) {
        throw new Error('The API did not return a book array.');
    }

    return books;
}

// --- Server orders and purchase submission ---

async function loadOrdersFromApi() {
    const response = await fetch('/api/orders', { cache: 'no-store' });
    if (!response.ok) throw new Error('Failed to load orders: HTTP ' + response.status);
    const orders = await response.json();
    if (!Array.isArray(orders)) throw new Error('The API did not return an order array.');
    return orders;
}

// Admin only. decision is 'approve' or 'deny'; resolves to the updated order.
// Errors carry the HTTP status (409: already decided, 404: no such order).
async function decideCancellationInApi(orderId, decision) {
    const response = await fetch('/api/orders/' + orderId + '/cancellation/' + decision, { method: 'POST' });
    if (!response.ok) {
        const result = await response.json().catch(function () { return {}; });
        const error = new Error(result.error || result.title || 'HTTP ' + response.status);
        error.status = response.status;
        throw error;
    }
    return response.json();
}

// A lost response does not prove a failed purchase. Mark ambiguous outcomes so
// checkout can retry its exact saved request with the same idempotency key.
async function createOrderInApi(request) {
    let response;
    let result;
    try {
        response = await fetch('/api/orders', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(request)
        });
        result = await response.json();
    } catch (cause) {
        const error = new Error('The purchase result could not be confirmed. Use Retry confirmation to recover the same order safely.');
        error.uncertain = true;
        throw error;
    }
    if (!response.ok) {
        const validation = result.errors
            ? Object.values(result.errors).flat().join(' ') : '';
        const error = new Error(result.error || validation || result.title || 'HTTP ' + response.status);
        // A server failure might occur after the transaction committed.
        error.uncertain = response.status >= 500;
        throw error;
    }
    if (!result || !Number.isInteger(result.id) || !Array.isArray(result.items) ||
        !Number.isFinite(result.total)) {
        const error = new Error('The purchase response was incomplete. Use Retry confirmation to recover the same order safely.');
        error.uncertain = true;
        throw error;
    }
    return result;
}

// --- Individual catalog reads and mutations ---
// Updates carry a revision token; HTTP 409 means the view must be refreshed.

async function loadBookFromApi(bookId) {
    const response = await fetch('/api/books/' + bookId);
    const result = await response.json();

    if (!response.ok) {
        throw new Error(
            result.error || result.title || 'HTTP ' + response.status
        );
    }

    return result;
}

async function updateBookInApi(book) {
    const response = await fetch('/api/books/' + book.id, {
        method: 'PUT',
        headers: {
            'Content-Type': 'application/json'
        },
        body: JSON.stringify(book)
    });

    const result = await response.json();

    if (!response.ok) {
        throw new Error(
            result.error || result.title || 'HTTP ' + response.status
        );
    }

    return result;
}

async function createBookInApi(book) {
    const response = await fetch('/api/books', {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json'
        },
        body: JSON.stringify(book)
    });

    const result = await response.json();

    if (!response.ok) {
        throw new Error(
            result.error || result.title || 'HTTP ' + response.status
        );
    }

    return result;
}

async function deleteBookInApi(bookId) {
    const response = await fetch('/api/books/' + bookId, {
        method: 'DELETE'
    });

    if (!response.ok) {
        const result = await response.json();

        throw new Error(
            result.error || result.title || 'HTTP ' + response.status
        );
    }
}

